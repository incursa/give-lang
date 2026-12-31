using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private static readonly AsyncLocal<int> Ambient = new();

    public static void Check()
    {
        foreach (var arm in new[] { "direct", "matched", "give" })
            foreach (var trace in new[] { false, true })
                foreach (var scenario in new[] { "ready", "over", "left", "right", "both", "reverse", "pre",
                    "stop", "fail-left", "fail-right", "fail-both", "fail-reverse", "throw", "null",
                    "foreign", "context", "context-held", "held-error", "cancel-error", "same" })
                    PairCheck(arm, trace, scenario);
    }

    private static void PairCheck(string arm, bool tracing, string mode)
    {
        string label = $"{arm}/{tracing}/{mode}";
        void Assert(bool ok, string reason)
        {
            if (!ok) throw new InvalidDataException($"{label} {reason}");
        }
        using var generated = tracing ? CallbackTrace.Begin() : null;
        using var matched = tracing ? ControlTrace.Begin() : null;
        using var stop = new CancellationTokenSource();
        bool direct = arm == "direct";
        bool mutate = mode is "context" or "context-held";
        Ambient.Value = 7;
        var sync = new SynchronizationContext();
        Assert(SynchronizationContext.Current == null, "outer synchronization context");
        Exception[] errors = [new IOException("left"), new IOException("right")];
        var other = new OperationCanceledException(new CancellationToken(true));
        var sources = new[] { new TaskCompletionSource<int>(), new TaskCompletionSource<int>() };
        bool[] held = [mode is "left" or "both" or "reverse" or "stop" or "fail-reverse" or "context-held"
                             or "cancel-error",
                       mode is "right" or "both" or "reverse" or "stop" or "fail-reverse" or "held-error"
                             or "cancel-error"];
        int[] values = [mode == "over" ? int.MaxValue : 11, 4];
        bool[] fails = [mode is "fail-left" or "fail-both" or "fail-reverse" or "held-error" or "cancel-error",
                        mode is "fail-right" or "fail-both" or "fail-reverse"];
        int count = 0;
        Provider Reader(int index) => (id, token) =>
        {
            int i = count++;
            Assert((i == index || mode == "same") && id == 17 && token == stop.Token, "argument or admission");
            Assert(Ambient.Value == (direct && mutate && i == 1 ? 99 : 7), "ambient leak");
            Assert(SynchronizationContext.Current == (direct && mutate && i == 1 ? sync : null), "sync leak");
            if (i == 0 && mutate)
            {
                Ambient.Value = 99;
                SynchronizationContext.SetSynchronizationContext(sync);
            }
            if (i == 0 && mode == "throw") throw errors[0];
            if (i == 0 && mode == "null") return null!;
            if (i == 0 && mode == "foreign") return Task.FromException<int>(other);
            if (held[i]) return sources[i].Task;
            return fails[i] ? Task.FromException<int>(errors[i]) : Task.FromResult(values[i]);
        };
        if (mode == "pre") stop.Cancel();
        var left = Reader(0);
        var result = Select(arm)(17, left, mode == "same" ? left : Reader(1), stop.Token);
        int expected = mode == "pre" ? 0 : direct && mode == "throw" ? 1 : 2;
        Assert(count == expected && Ambient.Value == 7 && SynchronizationContext.Current == null, "prefix");
        if (held.Any(x => x))
        {
            Assert(count == 2 && !result.IsCompleted, "did not admit both before release");
            if (mode is "stop" or "cancel-error") stop.Cancel();
            int outstanding = held.Count(x => x);
            foreach (int i in mode is "reverse" or "fail-reverse" ? new[] { 1, 0 } : new[] { 0, 1 })
            {
                if (!held[i]) continue;
                Assert(!result.IsCompleted && !sources[i].Task.IsCompleted, "early settlement");
                if (fails[i]) sources[i].SetException(errors[i]);
                else sources[i].SetResult(values[i]);
                if (--outstanding > 0) Assert(!result.IsCompleted, "sibling not drained");
            }
        }
        else if (mode == "ready") Assert(result.IsCompletedSuccessfully, "unexpected suspension");

        Exception? failure = null;
        int? answer = null;
        try { answer = result.GetAwaiter().GetResult(); }
        catch (Exception e) { failure = e; }
        Assert(count == expected && Ambient.Value == 7 && SynchronizationContext.Current == null, "final context");
        Assert(mode switch
        {
            "pre" or "stop" => result.IsCanceled && failure is OperationCanceledException c && c.CancellationToken == stop.Token,
            "fail-left" or "throw" or "held-error" or "cancel-error" => ReferenceEquals(errors[0], failure),
            "fail-right" => ReferenceEquals(errors[1], failure),
            "fail-both" or "fail-reverse" => failure is AggregateException agg && agg.InnerExceptions.SequenceEqual(errors),
            "null" => direct ? failure is NullReferenceException :
                failure is InvalidDataException { Message: "A CLR read returned a null task." },
            "foreign" => direct ? ReferenceEquals(failure, other) :
                failure is InvalidDataException { Message: "Callback cancellation did not match the invocation." }
                && ReferenceEquals(failure.InnerException, other),
            _ => failure == null && answer == unchecked(values[0] + values[1])
        }, "outcome " + (failure?.ToString() ?? answer?.ToString()));
        if (tracing)
        {
            CallbackEvent[] events = arm == "give" ? generated!.Snapshot() : matched!.Snapshot();
            Assert((arm == "give" ? matched!.Snapshot() : generated!.Snapshot()).Length == 0, "trace cross-talk");
            Assert(events.Length == (direct ? 0 : 2 * expected), "trace count");
            if (!direct && count != 0)
            {
                Assert(events.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, events.Length)), "trace ids");
                Assert(events.Where(e => e.Phase == "start").Select(e => e.Slot).SequenceEqual([2, 3]), "start order");
                for (int i = 0; i < 2; i++)
                {
                    var entry = events.Where(e => e.Slot == i + 2).ToArray();
                    string phase = fails[i] || (i == 0 && mode is "throw" or "null" or "foreign") ? "failed" : "ok";
                    Assert(entry.All(e => e.Export == "Balance" && e.Import == (i == 0 ? "Asset" : "Offset"))
                        && entry.Select(e => e.Phase).SequenceEqual(["start", phase]), "slot phase");
                }
            }
        }
        Console.WriteLine($"PASS {label} {count} {failure?.GetType().Name ?? "ok"}");
    }
}
