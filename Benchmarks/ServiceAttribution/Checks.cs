using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private static readonly AsyncLocal<int> Ambient = new();

    public static void Check()
    {
        foreach (string arm in new[] { "direct", "matched", "give" })
        {
            foreach (string test in new[] { "denied", "precancel", "zero", "context", "held-context" })
                Probe(arm, test, test == "held-context" ? 1 : 0);
            foreach (int at in new[] { 1, 2, 3 })
                foreach (string test in new[] { "held", "fail", "throw", "held-fail", "held-stop",
                                                "cancel", "foreign", "null" })
                    Probe(arm, test, at);
        }
    }

    private static void Probe(string arm, string test, int at)
    {
        bool direct = arm == "direct", held = test.StartsWith("held", StringComparison.Ordinal);
        bool context = test.EndsWith("context", StringComparison.Ordinal);
        string tag = $"{arm}/{test}/{at}";
        void Assert(bool ok)
        {
            if (!ok) throw new InvalidDataException(tag);
        }
        using var trace = CallbackTrace.Begin();
        using var control = ControlTrace.Begin();
        using var stop = new CancellationTokenSource();
        var foreign = new OperationCanceledException(new CancellationToken(true));
        var error = new IOException("read");
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var incoming = new List<int>();
        Ambient.Value = 17;
        Assert(SynchronizationContext.Current == null);
        var changed = new SynchronizationContext();
        int[] result = [0, test == "denied" ? 0 : 1, test == "zero" ? 0 : 10, 1209];
        Provider Read(int slot) => (n, token) =>
        {
            Assert(token == stop.Token && slot == incoming.Count + 1 && n == (slot == 3 ? 1202 : 2));
            incoming.Add(n);
            Assert(Ambient.Value == (direct && context && slot > 1 ? 19 : 17));
            Assert(SynchronizationContext.Current == (direct && test == "context" && slot > 1 ? changed : null));
            if (context && slot == 1)
            {
                Ambient.Value = 19;
                SynchronizationContext.SetSynchronizationContext(changed);
            }
            if (slot == at)
            {
                if (held) return release.Task;
                if (test == "throw") throw error;
                if (test == "fail") return Task.FromException<int>(error);
                if (test == "null") return null!;
                if (test == "foreign") return Task.FromException<int>(foreign);
                if (test == "cancel")
                {
                    stop.Cancel();
                    return Task.FromCanceled<int>(token);
                }
            }
            return Task.FromResult(result[slot]);
        };
        if (test == "precancel") stop.Cancel();
        Task<int> pending = Select(arm)(2, Read(1), Read(2), Read(3), stop.Token);
        Assert(Ambient.Value == 17 && SynchronizationContext.Current == null);
        if (held)
        {
            Assert(!pending.IsCompleted && incoming.Count == at && !release.Task.IsCompleted);
            if (test == "held-stop") stop.Cancel();
            Assert(!pending.IsCompleted);
            if (test == "held-fail") release.SetException(error);
            else release.SetResult(result[at]);
        }
        else Assert(pending.IsCompleted);

        int? answer = null;
        Exception? fault = null;
        try { answer = pending.GetAwaiter().GetResult(); }
        catch (Exception ex) { fault = ex; }
        Assert(Ambient.Value == 17 && SynchronizationContext.Current == null);
        int count = test switch
        {
            "denied" => 1, "zero" => 2, "precancel" => 0,
            "context" or "held-context" or "held" => 3,
            _ => at
        };
        Assert(incoming.Count == count);
        Assert(test switch
        {
            "precancel" or "held-stop" or "cancel" => pending.IsCanceled &&
                fault is OperationCanceledException ex && ex.CancellationToken == stop.Token,
            "null" => direct ? fault is NullReferenceException :
                fault is InvalidDataException { Message: "A CLR read returned a null task." },
            "foreign" => direct ? ReferenceEquals(fault, foreign) :
                fault is InvalidDataException { Message: "Callback cancellation did not match the invocation." }
                && ReferenceEquals(fault.InnerException, foreign),
            "throw" or "fail" or "held-fail" => ReferenceEquals(fault, error),
            "zero" => fault is InvalidDataException { Message: "division by zero" },
            _ => fault == null && answer == (test == "denied" ? -1 : 1209)
        });
        List<CallbackEvent> expected = [];
        for (int i = 1; i <= count; i++)
        {
            int slot = i == 1 ? 2 : i == 2 ? 3 : 7;
            string name = i == 1 ? "Authorize" : i == 2 ? "Lookup" : "Publish";
            string phase = i != at ? "ok" : test switch
            {
                "cancel" => "canceled",
                "null" or "foreign" or "fail" or "throw" or "held-fail" => "failed",
                _ => "ok"
            };
            expected.Add(new(expected.Count + 1, "Quote", slot, name, "start"));
            expected.Add(new(expected.Count + 1, "Quote", slot, name, phase));
        }
        Assert(trace.Snapshot().SequenceEqual(arm == "give" ? expected : []));
        Assert(control.Snapshot().SequenceEqual(arm == "matched" ? expected : []));
        Console.WriteLine($"PASS {tag} {count} {fault?.GetType().Name ?? "ok"} {expected.Count}");
    }
}
