using System.Security.Cryptography;
using System.Text.Json;
using Independent;
using Matched;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace Dual;

internal static class Program
{
    private enum Shape { Balance, Forward, Opposite }
    private enum Case
    {
        Held, ThrowLeft, NullLeft, BothThrow, BothFault, Duplicate, CancelBetween,
        LateCancel, LateFault, Own, Foreign, Unrequested, PreCanceled, Simultaneous
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    private static void Verify(string root, string expected, string folder, Type api, params string[] names)
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, folder, "api.json")));
        void Pin(Type type, string key)
        {
            string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(type.Assembly.Location)));
            Require(digest == file.RootElement.GetProperty(key).GetString(), key);
            Console.Error.WriteLine($"{folder} {key} {digest}");
        }
        Pin(api, "assemblySha256");
        Pin(typeof(AsyncFrame), "runtimeSha256");
        using var model = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, folder + ".json")));
        var exports = model.RootElement.GetProperty("exports").EnumerateArray().ToArray();
        foreach (var name in names)
        {
            var entry = exports.Single(e => e.GetProperty("name").GetString() == name);
            string? strategy = entry.GetProperty("cil").GetProperty("strategy").GetString();
            Require(strategy == expected, $"{name} expected {expected}, observed {strategy}");
            Console.Error.WriteLine($"{name} {strategy}");
        }
    }

    private static Task<int> Invoke(Shape shape, Provider load, CancellationToken token) => shape switch
    {
        Shape.Balance => Flows.Balance(5, load, load, token),
        Shape.Forward => Reads.Forward(11, 17, load, token),
        Shape.Opposite => Reads.Opposite(11, 17, load, token),
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    private static async Task<(int? Value, Exception? Error)> Observe(Task<int> task)
    {
        try { return (await task, null); }
        catch (Exception error) { return (null, error); }
    }

    private static async Task Pair(Shape shape, Case kind, bool tracing, bool rightFirst)
    {
        string label = $"{shape} {kind} trace={tracing} rightFirst={rightFirst}";
        using var caller = new CancellationTokenSource();
        if (kind == Case.PreCanceled) caller.Cancel();
        var left = new IOException("left");
        var right = kind == Case.Duplicate ? left : new IOException("right");
        var stopped = new OperationCanceledException("sentinel",
            kind == Case.Foreign ? new CancellationToken(true) : caller.Token);
        TaskCompletionSource<int>[] held = [new(), new()];
        var ambient = new AsyncLocal<int> { Value = 23 };
        List<int> keys = [];
        Task<int> Load(int key, CancellationToken token)
        {
            int i = keys.Count;
            keys.Add(key);
            Require(ambient.Value == 23 && token == caller.Token && !token.IsCancellationRequested, label);
            if (kind == Case.BothThrow) throw i == 0 ? left : right;
            if (i == 0)
            {
                if (kind == Case.ThrowLeft) throw left;
                if (kind == Case.NullLeft) return null!;
                if (kind == Case.CancelBetween) caller.Cancel();
            }
            return held[i].Task;
        }

        var trace = tracing ? CallbackTrace.Begin() : null;
        Task<int> job;
        using (trace) job = Invoke(shape, Load, caller.Token);
        int count = kind switch { Case.PreCanceled => 0, Case.CancelBetween => 1, _ => 2 };
        int[] inputs = shape == Shape.Balance ? [5, 5] : [11, 17];
        Require(keys.SequenceEqual(inputs.Take(count)), label + " admission");
        var first = Observe(job);
        var second = Observe(job);
        var pending = Enumerable.Range(0, count).Where(i => kind != Case.BothThrow &&
            !(i == 0 && kind is Case.ThrowLeft or Case.NullLeft)).ToArray();
        if (rightFirst) Array.Reverse(pending);
        if (pending.Length != 0) Require(!job.IsCompleted, label + " early return");

        ambient.Value = 42;
        await Task.Yield();
        using var unrelated = CallbackTrace.Begin();
        if (kind is Case.LateCancel or Case.LateFault or Case.Own or Case.Foreign) caller.Cancel();
        void Release(int i)
        {
            if (kind is Case.BothFault or Case.Duplicate or Case.Simultaneous)
                held[i].SetException(i == 0 ? left : right);
            else if (i == 0 && kind is Case.Own or Case.Foreign or Case.Unrequested) held[i].SetException(stopped);
            else if (i == 1 && kind == Case.LateFault) held[i].SetException(right);
            else held[i].SetResult(i == 0 ? 6 : 4);
        }
        if (kind == Case.Simultaneous)
            await Task.WhenAll(pending.Select(i => Task.Run(() => Release(i))));
        else foreach (int i in pending)
        {
            Require(!job.IsCompleted && !first.IsCompleted && !second.IsCompleted, label + " missed drain");
            Release(i);
        }

        var (value, error) = await first;
        var other = await second;
        Require(other.Value == value && ReferenceEquals(other.Error, error), label + " observers");
        Require(ambient.Value == 42 && unrelated.Snapshot().Length == 0 && keys.Count == count, label + " leaked");
        bool ok = kind switch
        {
            Case.Held => value == (shape == Shape.Balance ? 10 : 2),
            Case.BothThrow or Case.BothFault or Case.Duplicate or Case.Simultaneous =>
                error is AggregateException { InnerExceptions: [var a, var b] } &&
                ReferenceEquals(a, left) && ReferenceEquals(b, right),
            Case.ThrowLeft => ReferenceEquals(error, left),
            Case.NullLeft => error is InvalidDataException { Message: "A CLR read returned a null task." },
            Case.LateFault => ReferenceEquals(error, right),
            Case.Own => job.IsCanceled && ReferenceEquals(error, stopped),
            Case.Foreign or Case.Unrequested => error is InvalidDataException && ReferenceEquals(error.InnerException, stopped),
            _ => job.IsCanceled && error is OperationCanceledException e && e.CancellationToken == caller.Token
        };
        Require(ok, label + " outcome " + error);
        if (trace != null)
        {
            var events = trace.Snapshot();
            int[] slots = shape switch { Shape.Balance => [2, 3], Shape.Forward => [3, 4], _ => [4, 3] };
            Require(events.Length == 2 * count && events.Select((e, i) => e.Sequence == i + 1).All(x => x) &&
                events.Where(e => e.Phase == "start").Select(e => e.Slot).SequenceEqual(slots.Take(count)), label);
            for (int i = 0; i < count; i++)
            {
                string name = shape == Shape.Balance ? (i == 0 ? "Asset" : "Offset") : "Load";
                string phase = kind switch
                {
                    Case.BothThrow or Case.BothFault or Case.Duplicate or Case.Simultaneous => "failed",
                    Case.NullLeft or Case.ThrowLeft or Case.Foreign or Case.Unrequested when i == 0 => "failed",
                    Case.LateFault when i == 1 => "failed",
                    Case.Own when i == 0 => "canceled",
                    _ => "ok"
                };
                var occurrence = events.Where(e => e.Slot == slots[i]).ToArray();
                Require(occurrence.All(e => e.Import == name && e.Export == shape.ToString()) &&
                    occurrence.Select(e => e.Phase).SequenceEqual(["start", phase]), label + " trace");
            }
        }
        Console.WriteLine($"{label} {job.Status} {value} {error?.GetType().Name}");
    }

    private static async Task Arithmetic(int a, int b)
    {
        Task<int> Load(int n, CancellationToken _) => Task.FromResult(n);
        var div = await Observe(Reads.Ratio(a, b, Load, default));
        var mod = await Observe(Reads.Remainder(a, b, Load, default));
        bool valid = b == 0
            ? div.Error is InvalidDataException && mod.Error is InvalidDataException
            : div.Value == unchecked((int)((long)a / b)) && mod.Value == (long)a % b;
        Require(valid && await Reads.Product(a, b, Load, default) == unchecked(a * b) &&
            await Reads.Below(a, b, Load, default) == (a < b ? 1 : 0), $"arithmetic {a} {b}");
        Console.WriteLine($"math {a} {b} {div.Value} {mod.Value}");
    }

    // Reuse one delegate across both slots and two identical calls. Release
    // each request from the other observer's trace scope.
    private static async Task Overlap()
    {
        using var a = new CancellationTokenSource();
        using var b = new CancellationTokenSource();
        TaskCompletionSource<int>[] held = [new(), new(), new(), new()];
        int i = 0, j = 2;
        Task<int> Load(int n, CancellationToken token)
        {
            Require(n == 5 && (token == a.Token || token == b.Token), "overlap arguments");
            return held[token == a.Token ? i++ : j++].Task;
        }
        Provider same = Load;
        using var first = CallbackTrace.Begin();
        var x = Flows.Balance(5, same, same, a.Token);
        Task<int> y;
        var second = CallbackTrace.Begin();
        using (second)
        {
            y = Flows.Balance(5, same, same, b.Token);
            Require(i == 2 && j == 4, "overlap admission");
            held[1].SetResult(5);
            held[0].SetResult(6);
            Require(await x == 11 && !y.IsCompleted && second.Snapshot().Length == 2, "first observer");
        }
        held[2].SetResult(7);
        held[3].SetResult(8);
        Require(await y == 15 && first.Snapshot().Length == 4 && second.Snapshot().Length == 4,
            "second observer");
        Console.WriteLine("overlap 11 15");
    }

    // CLR-specific observation. A notification during Asset restoration writes
    // another AsyncLocal. Restoring that second local can itself cancel Offset.
    private static async Task<bool> Restoration(bool tracing, bool suspend, bool cancel)
    {
        using var caller = new CancellationTokenSource();
        using var trace = tracing ? CallbackTrace.Begin() : null;
        var held = new TaskCompletionSource<int>();
        int armed = 1, seen = -1;
        var offset = new AsyncLocal<int>(e =>
        {
            if (cancel && e is { ThreadContextChanged: true, PreviousValue: 99, CurrentValue: 4 })
                caller.Cancel();
        }) { Value = 4 };
        var owner = new AsyncLocal<int>(e =>
        {
            if (e is { ThreadContextChanged: true, PreviousValue: 67, CurrentValue: 1 } &&
                Interlocked.Exchange(ref armed, 0) == 1) offset.Value = 99;
        }) { Value = 1 };
        Task<int> Asset(int _, CancellationToken token)
        {
            owner.Value = 67;
            return suspend ? held.Task : Task.FromResult(6);
        }

        var job = Flows.Balance(5, Asset, (_, _) => Task.FromResult(seen = offset.Value), caller.Token);
        bool restored = offset.Value == 4 && owner.Value == 1 && armed == 0;
        if (suspend)
        {
            restored &= !job.IsCompleted;
            held.SetResult(6);
        }
        var (value, error) = await Observe(job);
        Console.WriteLine($"CLR tracing={tracing} suspend={suspend} cancel={cancel} seen={seen} {job.Status} {value}");
        return restored && (cancel
            ? seen == -1 && job.IsCanceled && error is OperationCanceledException e && e.CancellationToken == caller.Token
            : seen == 4 && value == 10);
    }

    // .NET only. Run on Main's initial stack, with inline completion enabled.
    // On the first reply the provider restores owner=1 from a foreign context.
    // Each transition writes a different local. The final notification observes
    // which context was restored before the other read had a chance to settle.
    private static bool ForeignRelease(bool tracing, bool rightFirst)
    {
        bool passed = false;
        ExecutionContext.Run(ExecutionContext.Capture()!, _ =>
        {
            using var caller = new CancellationTokenSource();
            using var trace = tracing ? CallbackTrace.Begin() : null;
            TaskCompletionSource<int>[] held = [new(), new()];
            int calls = 0, phase = 0, seen = -1;
            AsyncLocal<int> first = null!;
            var second = new AsyncLocal<int>(e =>
            {
                if (e is { ThreadContextChanged: true, PreviousValue: 1, CurrentValue: 0 } &&
                    Interlocked.CompareExchange(ref phase, 0, 3) == 3)
                {
                    seen = first.Value;
                    if (seen == 0) caller.Cancel();
                }
            });
            first = new AsyncLocal<int>(e =>
            {
                if (e is { ThreadContextChanged: true, PreviousValue: 1, CurrentValue: 0 } &&
                    Interlocked.CompareExchange(ref phase, 3, 2) == 2) second.Value = 1;
            });
            var owner = new AsyncLocal<int>(e =>
            {
                if (e is { ThreadContextChanged: true, CurrentValue: 1 } &&
                    Interlocked.CompareExchange(ref phase, 2, 1) == 1) first.Value = 1;
            }) { Value = 1 };

            Provider load = (key, token) =>
            {
                Require(key == 17 && token == caller.Token, "foreign release arguments");
                return held[calls++].Task;
            };
            var job = Flows.Balance(17, load, load, caller.Token);
            Require(calls == 2 && !job.IsCompleted, "foreign release admission");
            owner.Value = 2;
            Volatile.Write(ref phase, 1);
            held[rightFirst ? 1 : 0].SetResult(6);
            bool canceled = caller.IsCancellationRequested;
            bool pending = !job.IsCompleted;
            held[rightFirst ? 0 : 1].SetResult(4);
            var (value, error) = Observe(job).GetAwaiter().GetResult();
            passed = pending && canceled && seen == 0 && job.IsCanceled &&
                error is OperationCanceledException e && e.CancellationToken == caller.Token &&
                owner.Value == 2 && first.Value == 0 && second.Value == 0;
            if (!passed)
                Console.Error.WriteLine($"CLR foreign release tracing={tracing} rightFirst={rightFirst} " +
                    $"seen={seen} canceledBeforeSecond={canceled} pending={pending} {job.Status} {value}");
        }, null);
        return passed;
    }

    private static async Task<int> Main(string[] args)
    {
        Verify(args[0], args[1], "flows", typeof(Flows), "Balance");
        Verify(args[0], args[1], "reads", typeof(Reads), "Forward", "Opposite", "Ratio", "Remainder", "Product", "Below");
        int failures = 0;
        foreach (bool tracing in new[] { false, true })
        foreach (bool rightFirst in new[] { false, true })
            if (!ForeignRelease(tracing, rightFirst)) failures++;

        foreach (var shape in Enum.GetValues<Shape>())
        foreach (var kind in Enum.GetValues<Case>())
        foreach (bool tracing in new[] { false, true })
        foreach (bool rightFirst in new[] { false, true })
            await Pair(shape, kind, tracing, rightFirst);
        foreach (var (a, b) in new[] { (int.MinValue, -1), (int.MinValue, 0), (int.MaxValue, 2),
                                       (-7, 3), (7, -3), (0, 0), (1, 1) })
            await Arithmetic(a, b);
        await Overlap();
        foreach (bool tracing in new[] { false, true })
        foreach (bool suspend in new[] { false, true })
        foreach (bool cancel in new[] { false, true })
            if (!await Restoration(tracing, suspend, cancel)) failures++;
        if (failures != 0) Console.Error.WriteLine($"CLR restoration failures: {failures}");
        return failures == 0 ? 0 : 2;
    }
}
