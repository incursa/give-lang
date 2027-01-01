using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

if (args is ["controls"])
{
    Job.Check();
    return;
}
if (args is ["simulate", "completed" or "held", _])
{
    Job.Simulate(args[1], args[2]);
    return;
}

if (args.Length != 6 || args[0] != "measure" || args[1] is not ("completed" or "held"))
    throw new ArgumentException("Expected measure, scope, arm, archive, lock and hold.");
// The approved parent collector must hold the existing external flock for the full schedule.
string archive = Path.GetFullPath(args[3]);
if (!Directory.Exists(archive)) throw new InvalidOperationException("archive");
foreach (var (key, path) in new[] { ("GIVE_LAB_LOCK", args[4]), ("GIVE_LAB_HOLD", args[5]) })
{
    if (!Path.IsPathFullyQualified(path) || Environment.GetEnvironmentVariable(key) != path ||
        !File.Exists(path) || !Path.GetRelativePath(archive, path).StartsWith("../", StringComparison.Ordinal))
        throw new InvalidOperationException("external reservation");
}
if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
    throw new PlatformNotSupportedException();
Job.RunLoad(args[1], args[2]);

sealed partial class Job
{
    private delegate Task<int> Double(int id, Provider a, Provider b, CancellationToken ct);
    private const int Capacity = 8, Burst = 16;
    private readonly bool held;
    private readonly Double service;
    private readonly Task<int>[] cache = Enumerable.Range(0, 8192).Select(Task.FromResult).ToArray();
    private readonly Call[] calls;
    private readonly long frequency;
    private readonly bool simulated;
    private long logical;
    private long origin;
    private int active, completed;
    private long Now => simulated ? logical : Stopwatch.GetTimestamp() - origin;

    private Job(int bursts, string mode, string arm, bool simulate = false)
    {
        simulated = simulate;
        frequency = simulated ? 1_000_000 : Stopwatch.Frequency;
        held = mode == "held";
        service = Select(arm);
        calls = Enumerable.Range(0, bursts * Burst).Select(i => new Call(this, i)).ToArray();
    }

    private sealed class Call
    {
        private readonly Job job;
        private readonly int index, account;
        private readonly Provider asset, offset;
        private readonly Action consume;
        private readonly bool fail;
        private Exception? expected, unexpected;
        private Task<int>? serviceTask;
        private TaskCompletionSource<int>? pending;
        private int result, order, attempts;
        private bool observedFault;
        private long start, issue, second, returned, released = -1, done;
        public long Due => issue + (job.frequency + 4999) / 5000;

        public Call(Job owner, int i)
        {
            job = owner;
            index = i;
            account = i % 2048 + 1;
            fail = i % 128 == (17 * (i / 128) + 13) % 128;
            asset = Asset;
            offset = Offset;
            consume = Consume;
        }

        private Task<int> Asset(int key, CancellationToken token)
        {
            if (++attempts != 1 || key != account || token.CanBeCanceled || order != 0) throw new InvalidDataException("asset");
            issue = job.Now;
            order = 1;
            if (fail) expected = new InvalidDataException("scheduled fault");
            if (job.held)
            {
                pending = new();
                return pending.Task;
            }
            return expected is null ? job.cache[key + 17] : Task.FromException<int>(expected);
        }

        private Task<int> Offset(int key, CancellationToken token)
        {
            if (++attempts != 2 || key != account || token.CanBeCanceled || order != 1) throw new InvalidDataException("offset");
            second = job.Now;
            order = 12;
            return job.cache[3 * key + 11];
        }

        public void Start()
        {
            start = job.Now;
            var call = job.service(account, asset, offset, default);
            returned = job.Now;
            serviceTask = call;
            if (order != 12 || call.IsCompleted == job.held || job.held != (pending is not null))
                throw new InvalidDataException("admission");
            if (job.held)
                call.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(consume);
            else
                Consume();
        }

        public void Release()
        {
            var source = pending ?? throw new InvalidDataException("missing hold");
            if (serviceTask!.IsCompleted || source.Task.IsCompleted || released != -1)
                throw new InvalidDataException("early settlement");
            pending = null;
            released = job.Now;
            if (released < Due) throw new InvalidDataException("early release");
            if (expected is { } error) source.SetException(error);
            else source.SetResult(account + 17);
        }

        private void Consume()
        {
            try { result = serviceTask!.GetAwaiter().GetResult(); }
            catch (Exception e)
            {
                if (ReferenceEquals(e, expected) && serviceTask!.IsFaulted)
                {
                    observedFault = true;
                    result = -1;
                }
                else unexpected = e;
            }
            done = job.Now;
            serviceTask = null;
            expected = null;
            Interlocked.Decrement(ref job.active);
            Interlocked.Increment(ref job.completed);
        }

        public void Verify()
        {
            if (attempts != 2 || observedFault != fail || unexpected is not null ||
                result != (fail ? -1 : 4 * account + 28) ||
                order != 12 || done < returned || (job.held && (released < Due || done < released)))
                throw new InvalidDataException("settlement " + index, unexpected);
        }

        public void Write() => Console.WriteLine(
            $"{index}|{account}|{start}|{issue}|{second}|{returned}|{released}|{done}|{order}|{result}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Delay { public long Seconds, Nanoseconds; }

    [DllImport("libSystem.B.dylib", EntryPoint = "nanosleep", SetLastError = true)]
    private static extern int SleepFor(ref Delay duration, IntPtr remainder);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Usage
    {
        [FieldOffset(0)] public long UserSec;
        [FieldOffset(8)] public int UserUs;
        [FieldOffset(16)] public long KernelSec;
        [FieldOffset(24)] public int KernelUs;
        public readonly long User => checked(UserSec * 1_000_000 + UserUs);
        public readonly long Kernel => checked(KernelSec * 1_000_000 + KernelUs);
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "getrusage")]
    private static extern int GetUsage(int who, out Usage data);

    private void Dispatch()
    {
        int next = 0, release = 0;
        if (!simulated) origin = Stopwatch.GetTimestamp();
        while (Volatile.Read(ref completed) != calls.Length)
        {
            long now = Now;
            if (now > 30 * frequency) throw new TimeoutException("drain");
            long wake = held && release < next ? calls[release].Due : long.MaxValue;
            if (wake <= now)
            {
                calls[release++].Release();
                continue;
            }
            if (next < calls.Length && Volatile.Read(ref active) < Capacity)
            {
                long due = next / Burst * frequency / 1000;
                if (due <= now)
                {
                    Interlocked.Increment(ref active);
                    calls[next++].Start();
                    continue;
                }
                wake = Math.Min(wake, due);
            }
            // A queued continuation may free capacity before the next provider deadline.
            if (wake == long.MaxValue || (next < calls.Length && held &&
                Volatile.Read(ref active) == Capacity && next - release < Capacity))
            {
                Thread.Yield();
                continue;
            }
            if (simulated)
            {
                // Synthetic dispatcher stall in a separate verification process only.
                logical = wake == 17_000 ? wake + 2500 : wake;
                continue;
            }
            long remaining = wake - Now;
            if (remaining <= 0) continue;
            var delay = new Delay { Seconds = 0, Nanoseconds = remaining * 1_000_000_000L / frequency };
            if (SleepFor(ref delay, IntPtr.Zero) != 0 && Marshal.GetLastPInvokeError() != 4)
                throw new InvalidOperationException("nanosleep");
        }
        if (next != calls.Length || active != 0 || release != (held ? calls.Length : 0))
            throw new InvalidDataException("drain");
    }

    public static void Simulate(string mode, string arm)
    {
        var run = new Job(1024, mode, arm, simulate: true);
        run.Dispatch();
        foreach (var call in run.calls) call.Verify();
        Console.WriteLine($"virtual|{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}|{mode}|{arm}");
        foreach (var call in run.calls) call.Write();
    }

    public static void RunLoad(string mode, string arm)
    {
        var warm = new Job(128, mode, arm);
        warm.Dispatch();
        foreach (var call in warm.calls) call.Verify();
        var run = new Job(1024, mode, arm);
        if (GetUsage(0, out var before) != 0) throw new InvalidOperationException("CPU");
        long allocated = GC.GetTotalAllocatedBytes(true);
        run.Dispatch();
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        if (GetUsage(0, out var after) != 0) throw new InvalidOperationException("CPU");
        foreach (var call in run.calls) call.Verify();
        Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}|{mode}|{arm}");
        Console.WriteLine($"{run.frequency}|{after.User - before.User}|{after.Kernel - before.Kernel}|{allocated}");
        foreach (var call in run.calls) call.Write();
    }
}
