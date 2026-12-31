using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
    }

    public static void Check(string arm)
    {
        Job job = new(arm, [], "ready", false);
        foreach (bool observed in new[] { false, true })
        {
            foreach (string mode in new[] { "ready", "denied", "zero", "dormant", "precancel", "cancelable" })
                job.Probe(arm, observed, mode, 0);
            foreach (int position in new[] { 2, 7 })
            foreach (string mode in new[] { "held", "held-stop", "held-fault", "fail", "throw", "null", "foreign" })
                job.Probe(arm, observed, mode, position);
        }
        if (job.open == null) return;
        int calls = 0;
        Provider count = (x, _) => { calls++; return Task.FromResult(Rate(x)); };
        Provider grant = (_, _) => Task.FromResult(1);
        Provider deny = (_, _) => Task.FromResult(0);
        Provider echo = (x, _) => Task.FromResult(x);
        for (int i = 1; i <= 2048; i++)
        {
            int Read(Provider policy, Provider value) =>
                job.open(i, policy, value, echo, default).GetAwaiter().GetResult();
            Require(Read(deny, count) == -1 && calls == i - 1, "dormant lookup");
            Require(Read(grant, count) == 12000 / (3 * i + 1) + i && calls == i, "one lookup");
            Require(Read(grant, echo) == 12000 / i + i && calls == i, "rebind");
        }
        Console.WriteLine($"PASS {arm} rebind {calls}");
    }

    private void Probe(string arm, bool observed, string mode, int at)
    {
        using var stop = new CancellationTokenSource();
        using var trace = observed ? CallbackTrace.Begin() : null;
        using var control = observed ? ControlTrace.Begin() : null;
        var token = mode is "precancel" or "held-stop" or "cancelable" ? stop.Token : default;
        if (mode == "precancel") stop.Cancel();
        string label = $"{arm}/{observed}/{mode}/{at}";
        bool deny = mode is "denied" or "dormant", direct = arm == "direct";
        var id = mode is "dormant" or "zero" ? 1431655765 : 5;
        var pendingGate = new TaskCompletionSource<int>();
        var foreign = new OperationCanceledException(new CancellationToken(true));
        var error = new IOException("failure");
        var calls = new List<int>();
        Provider Read(int slot) => (x, ct) =>
        {
            Require(ct == token && x == (slot == 2 ? id : 755), label);
            calls.Add(slot);
            if (slot == at)
            {
                if (mode.StartsWith("held", StringComparison.Ordinal)) return pendingGate.Task;
                if (mode == "throw") throw error;
                if (mode == "fail") return Task.FromException<int>(error);
                if (mode == "null") return null!;
                if (mode == "foreign") throw foreign;
            }
            return Task.FromResult(slot == 2 ? (deny ? 0 : 1) : 762);
        };
        var task = open != null ? open(id, Read(2), lookup, Read(7), token) : bound!(id, Read(2), Read(7), token);
        if (mode.StartsWith("held", StringComparison.Ordinal))
        {
            Require(!pendingGate.Task.IsCompleted && !task.IsCompleted && calls.Last() == at, label);
            if (mode == "held-stop") stop.Cancel();
            Require(!task.IsCompleted, label);
            if (mode == "held-fault") pendingGate.SetException(error);
            else pendingGate.SetResult(at == 2 ? 1 : 762);
        }
        Exception? fault = null;
        int? result = null;
        try { result = task.GetAwaiter().GetResult(); }
        catch (Exception ex) { fault = ex; }
        Require(mode switch
        {
            "precancel" or "held-stop" => task.IsCanceled && fault is OperationCanceledException ex &&
                ex.CancellationToken == token,
            "zero" => fault is InvalidDataException { Message: "division by zero" },
            "null" => direct ? fault is NullReferenceException :
                fault is InvalidDataException { Message: "A CLR read returned a null task." },
            "foreign" => direct ? ReferenceEquals(fault, foreign) :
                fault is InvalidDataException && ReferenceEquals(fault.InnerException, foreign),
            "throw" or "fail" or "held-fault" => ReferenceEquals(fault, error),
            _ => fault == null && result == (deny ? -1 : 762)
        }, label);
        int end = mode == "precancel" ? 0 : deny || (at == 2 && mode != "held") ? 2 : mode == "zero" ? 3 : 7;
        Require(calls.SequenceEqual(new[] { 2, 7 }.Where(s => s <= end)), label);
        List<CallbackEvent> expected = [];
        foreach (var (slot, name) in new[] { (2, "Authorize"), (3, "Lookup"), (7, "Publish") })
        {
            if (slot > end) break;
            string phase = slot == at && mode is not ("held" or "held-stop") ? "failed" : "ok";
            expected.Add(new(expected.Count + 1, "Quote", slot, name, "start"));
            expected.Add(new(expected.Count + 1, "Quote", slot, name, phase));
        }
        if (observed)
        {
            Require(trace!.Snapshot().SequenceEqual(arm is "seq" or "open" or "bound" ? expected : []), label);
            Require(control!.Snapshot().SequenceEqual(arm is "matched" or "dynamic" ? expected : []), label);
        }
        Console.WriteLine($"PASS {label}");
    }
}
