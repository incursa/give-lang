using System.Runtime.CompilerServices;
using System.Text.Json;
using Generated;
using Monad.Runtime;

namespace CpuChecks;

internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Mix(int seed)
    {
        uint x = (uint)seed;
        for (int i = 0; i < 8_000_000; i++)
            x = unchecked((x ^ (x >> 13)) * 1664525 + 1013904223);
        return (int)x;
    }

    private static void Metadata()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "api.json")));
        var adaptive = new HashSet<string>(["Pair", "Cheap", "CommonParameter", "Selective", "BclPair", "Arrays"]);
        var exports = doc.RootElement.GetProperty("exports");
        Check(exports.GetArrayLength() == 15, "Missing CPU fixture");
        foreach (var e in exports.EnumerateArray())
        {
            string name = e.GetProperty("name").GetString()!;
            var cpu = e.GetProperty("cpu");
            Check(cpu.GetProperty("grainNanoseconds").GetInt32() == 75_000, $"Unexpected grain for {name}");
            string reason = name switch
            {
                "Shared" => "shared-slot",
                "Conditional" => "permission",
                "Asynchronous" or "Ordered" => "async-host",
                "Plain" => "cheap",
                _ => adaptive.Contains(name) ? "independent-kernels" : "no-binary-join"
            };
            Check(cpu.GetProperty("reason").GetString() == reason, $"Wrong static reason for {name}");
            string strategy = cpu.GetProperty("strategy").GetString()!;
            int? left = cpu.GetProperty("left").Deserialize<int?>();
            int? right = cpu.GetProperty("right").Deserialize<int?>();
            if (adaptive.Remove(name))
            {
                var graph = e.GetProperty("graph");
                int root = graph.GetProperty("result").GetInt32();
                var operands = graph.GetProperty("nodes")[root - 1].GetProperty("inputs");
                Check(strategy == "adaptive-pair" && left == operands[0].GetInt32() && right == operands[1].GetInt32(),
                    $"Missing or reversed operands for {name}");
            }
            else Check(strategy == "inline" && left == null && right == null, $"Unexpected fork in {name}");
        }
        Check(adaptive.Count == 0, "Missing adaptive export");
    }

    private static void Events(CpuEvent[] events, string export, string reason, int left, int right,
        bool overlap = false)
    {
        Check(events.Length == 4 && events.All(e => e.Export == export && e.Reason == reason),
            $"Expected four {export} {reason} events, saw {string.Join(",", events.Select(e => e.Reason))}");
        foreach (var id in new[] { left, right })
        {
            var branch = events.Where(e => e.Slot == id).ToArray();
            Check(branch.Length == 2 && branch[0].Phase == "start" && branch[1].Phase == "end" &&
                branch[0].Thread == branch[1].Thread && branch[0].Nanoseconds <= branch[1].Nanoseconds,
                $"Invalid {export} events for slot {id}");
        }
        if (overlap)
            Check(events[0].Phase == "start" && events[1].Phase == "start" && events[0].Thread != events[1].Thread,
                "Gated operands did not overlap on distinct threads");
        else
            Check(events.Select(e => e.Slot).SequenceEqual(new[] { left, left, right, right }) &&
                events.All(e => e.Thread == events[0].Thread), "Expected inline operand order");
    }

    private static async Task Ineligible()
    {
        using var trace = CpuExecution.Trace();
        int calls = 0;
        int Once(int x)
        {
            if (++calls != 1 || x != 4) throw new InvalidDataException("Repeated or dormant callback");
            return x;
        }
        Check(Cases.Shared(4, Once) == 11 && calls == 1, "Shared slot");
        calls = 0;
        Check(Cases.Discard(3, 4, Once) == 4 && calls == 1, "Unused branch");
        calls = 0;
        Check(Cases.Guarded(0, 3, 4, Once) == 4 && calls == 1, "Wrong guard");
        Check(Cases.Conditional(1, 3, 4, 5, x => x == 4 ? throw new Exception("Unselected") : x) == 8,
            "Conditional operand");
        Check(Cases.Plain(3, 4) == 7, "Direct addition");
        Check(Cases.BinaryCallback(3, 4, x => x, (x, y) => x - y) == -1, "Callback root");
        var log = new List<int>();
        int Record(int x) { log.Add(x); return x; }
        Check(Cases.Serial(3, 4, Record) == 7 && log.SequenceEqual(new[] { 4, 3 }),
            "Serial order must follow declarations even when operands are reversed");
        int sendCount = 0;
        Check(await Cases.Asynchronous(3, 4, x => x, (_, _) => throw new Exception("Unused read"), default) == 7,
            "Discarded asynchronous read");
        Check(await Cases.Ordered(3, 4, x => x, (_, _) => Task.FromResult(Interlocked.Increment(ref sendCount)),
            default) == 7 && sendCount == 1, "Ordered effect");
        Check(trace.Snapshot().Length == 0, "Ineligible export emitted CPU events");
    }

    private static void Sample(int expected)
    {
        using var trace = CpuExecution.Trace();
        Check(Cases.Pair(11, 7, Mix) == expected, "First result");
        var events = trace.Snapshot();
        Events(events, "Pair", "sample", 4, 3);
        Check(events.Select(e => e.Sequence).SequenceEqual(new[] { 1, 2, 3, 4 }), "Trace sequence");
        for (int i = 0; i < 3; i++) Check(Cases.Pair(11, 7, Mix) == expected, "Warmup result");
    }

    private static void Cheap()
    {
        // The first call can include JIT cost. Feed the moving estimate
        // repeated trivial work, then require an observed inline decision.
        for (int i = 0; i < 128; i++)
            Check(Cases.Cheap(5, 7, x => x) == 12, "Wrong cheap sum");
        using (var trace = CpuExecution.Trace())
        {
            Check(Cases.Cheap(5, 7, x => x) == 12, "Wrong traced cheap sum");
            Events(trace.Snapshot(), "Cheap", "below-grain", 3, 4);
        }

        // Only the shorter operand can be hidden by a fork.
        int Skew(int x) => x == 5 ? Mix(x) : x;
        int expected = unchecked(Mix(5) + 7);
        for (int i = 0; i < 3; i++)
            Check(Cases.Cheap(5, 7, Skew) == expected, "Asymmetric sum");
        using var asymmetric = CpuExecution.Trace();
        Check(Cases.Cheap(5, 7, Skew) == expected, "Wrong asymmetric result");
        Events(asymmetric.Snapshot(), "Cheap", "below-grain", 3, 4);
    }

    private static void InlineAllocations()
    {
        // Force inline so an isolated slow sample cannot start a worker.
        using var policy = CpuExecution.Limit(1);
        Func<int, int> identity = static x => x;
        _ = Measure();
        long best = Math.Min(Measure(), Measure());
        Check(best == 0, $"Cheap inline allocated {best} bytes in 8192 calls");

        long Measure()
        {
            int sum = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 8192; i++) sum += Cases.Cheap(5, 7, identity);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Check(sum == 8192 * 12, "Allocation test result");
            return bytes;
        }
    }

    private static void Single(int expected)
    {
        using var one = CpuExecution.Limit(1);
        using var trace = CpuExecution.Trace();
        Check(Cases.Pair(11, 7, Mix) == expected, "Single worker sum");
        Events(trace.Snapshot(), "Pair", "one-worker", 4, 3);
        var failure = new IOException("first operand");
        int calls = 0;
        try
        {
            Cases.Pair(11, 7, x =>
            {
                Check(++calls == 1 && x == 11, "Wrong first operand");
                throw failure;
            });
            throw new InvalidDataException("Lost synchronous error");
        }
        catch (IOException error) when (error == failure) { }
        Check(calls == 1, "Started a second inline operand after failure");
    }

    private static void Overlap(int expected)
    {
        using var trace = CpuExecution.Trace();
        using var both = new CountdownEvent(2);
        int Work(int x)
        {
            both.Signal();
            Check(both.Wait(Deadline), "Both callback entries must precede either reply");
            return Mix(x);
        }
        Check(Cases.Pair(11, 7, Work) == expected, "Gated pair sum");
        Events(trace.Snapshot(), "Pair", "parallel", 4, 3, overlap: true);
    }

    // Keep the single spare worker occupied. A second caller inheriting the
    // same limit must continue inline without sharing callbacks or waiting.
    private static void Busy(int expected)
    {
        using var active = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var first = Task.Factory.StartNew(() => Cases.Pair(1, 2, x =>
        {
            active.Signal();
            Check(release.Wait(Deadline), "The other caller could not make progress");
            return x * 3;
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Check(active.Wait(Deadline), "First invocation failed to claim the spare worker");
            using var trace = CpuExecution.Trace();
            Check(Cases.Pair(11, 7, Mix) == expected, "Concurrent invocations shared arguments");
            Events(trace.Snapshot(), "Pair", "busy", 4, 3);
        }
        finally { release.Set(); }
        Check(first.GetAwaiter().GetResult() == 9, "Concurrent invocations shared providers");
    }

    private static void Nested()
    {
        using var policy = CpuExecution.Limit(4);
        using var trace = CpuExecution.Trace();
        using var both = new CountdownEvent(2);
        int Outer(int seed)
        {
            int worker = Environment.CurrentManagedThreadId;
            both.Signal();
            Check(both.Wait(Deadline), "Outer pair failed to overlap");
            return Cases.CommonParameter(seed, x =>
            {
                Check(worker == Environment.CurrentManagedThreadId, "Nested work left the current worker");
                return Mix(x);
            });
        }
        Check(Cases.Pair(11, 7, Outer) == unchecked(2 * (Mix(11) + Mix(7))), "Nested result");
        var events = trace.Snapshot();
        Events([.. events.Where(e => e.Export == "Pair")], "Pair", "parallel", 4, 3, overlap: true);
        var nested = events.Where(e => e.Export == "CommonParameter").GroupBy(e => e.Thread).ToArray();
        Check(nested.Length == 2, "Expected both inline child invocations");
        foreach (var thread in nested) Events([.. thread], "CommonParameter", "nested", 2, 3);
    }

    private static void Failure(bool failLeft, bool failRight)
    {
        using var trace = CpuExecution.Trace();
        using var both = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var left = new IOException("left");
        var right = new IOException("right");
        int completed = 0;
        int Work(int x)
        {
            both.Signal();
            Check(both.Wait(Deadline), "Could not admit both operands for failure test");
            try
            {
                // If both fail, the right failure arrives first. The result
                // must still expose the left operand's original exception.
                int held = failRight ? 11 : 7;
                if (x == held)
                    Check(release.Wait(Deadline), "Failed to release the held operand");
                if (x == 11 && failLeft) throw left;
                if (x == 7 && failRight) throw right;
                return x;
            }
            finally { Interlocked.Increment(ref completed); }
        }
        var task = Task.Factory.StartNew(() =>
        {
            try { Cases.Pair(11, 7, Work); }
            catch (IOException e)
            {
                Check(Volatile.Read(ref completed) == 2, "Failed before the sibling drained");
                return e;
            }
            throw new InvalidDataException("No failure");
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            int first = failRight ? 3 : 4;
            Check(SpinWait.SpinUntil(() => trace.Snapshot().Any(e => e.Phase == "end" && e.Slot == first), Deadline),
                "Missing failing operand end event");
            Check(!task.IsCompleted, "Undrained operand escaped");
        }
        finally { release.Set(); }
        Check(task.GetAwaiter().GetResult() == (failLeft ? left : right), "Wrong failure precedence");
        Events(trace.Snapshot(), "Pair", "parallel", 4, 3, overlap: true);
    }

    private static void MoreKernels()
    {
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            int result = Cases.Selective(11, 7, x =>
            {
                Check(x == 11, "Speculated into a discarded callback");
                Interlocked.Increment(ref count);
                return Mix(x);
            });
            Check(result == unchecked(Mix(11) * 2), "Repeated parameter");
        }
        Check(count == 8, "Collapsed distinct occurrences");
        Check(Cases.BclPair("π", "ø") == "cf80c3b8", "BCL pair crossed data");
    }

    private static void Arrays()
    {
        byte[] source = [5, 9];
        byte[] expected = [11, (byte)Mix(11), 7, (byte)Mix(7)];
        byte[] Change(byte[] local, int marker)
        {
            local[0] = (byte)marker;
            local[1] = (byte)Mix(marker);
            return local;
        }
        for (int i = 0; i < 4; i++)
            Check(Cases.Arrays(source, 11, 7, Change).SequenceEqual(expected), "Array warmup");

        using var trace = CpuExecution.Trace();
        using var both = new CountdownEvent(2);
        byte[] result = Cases.Arrays(source, 11, 7, (local, marker) =>
        {
            Change(local, marker);
            both.Signal();
            Check(both.Wait(Deadline), "Array pair did not overlap");
            Check(local[0] == marker, "Operand callbacks shared a mutable input");
            return local;
        });
        Check(result.SequenceEqual(expected) && source[0] == 5 && source[1] == 9, "Array copy or operand order");
        Events(trace.Snapshot(), "Arrays", "parallel", 4, 5, overlap: true);
    }

    private static void Limits()
    {
        foreach (int workers in new[] { 0, 257 })
        {
            try
            {
                using var limit = CpuExecution.Limit(workers);
                throw new InvalidDataException($"Accepted {workers} workers");
            }
            catch (ArgumentOutOfRangeException) { }
        }
        using var max = CpuExecution.Limit(256);
    }

    private static async Task Main()
    {
        Metadata();
        Limits();
        using var policy = CpuExecution.Limit(2);
        await Ineligible();
        int expected = unchecked(Mix(11) + Mix(7));
        Sample(expected);
        Cheap();
        InlineAllocations();
        Single(expected);
        Overlap(expected);
        Busy(expected);
        Nested();
        Failure(true, false);
        Failure(false, true);
        Failure(true, true);
        Overlap(expected); // A failed pair must return its permit.
        MoreKernels();
        Arrays();
        Console.WriteLine("PASS 15 export decisions, exclusion, sample, grain, inline allocation, overlap, budgets, nesting, arrays and failure drain");
    }
}
