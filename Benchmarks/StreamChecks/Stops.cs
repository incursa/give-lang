using Monad.Runtime;

namespace StreamChecks;

internal static partial class Program
{
    private enum Stage { Pull, Project, Decide, Transform, Commit, Receipt }

    private static void Stop(Stage stage, bool fault)
    {
        using var cancel = new CancellationTokenSource();
        var error = new IOException("failure in " + stage);
        var observed = new List<(Stage, int)>();
        bool disposed = false;

        void Visit(Stage at, int key)
        {
            observed.Add((at, key));
            if (stage != at || key != 1) return;
            if (fault) throw error;
            cancel.Cancel();
        }

        IEnumerable<byte[]> Input()
        {
            try
            {
                for (byte key = 0; key < 6; key++)
                {
                    Visit(Stage.Pull, key);
                    yield return [key];
                }
            }
            finally { disposed = true; }
        }

        BufferOperation Map(Stage at) => Copy with
        {
            Invoke = (raw, target) =>
            {
                Visit(at, raw[0]);
                return Copy.Invoke(raw, target);
            }
        };
        var options = Options with
        {
            Workers = 1, Window = 3,
            Observe = (_, _, digest) => Visit(Stage.Receipt, digest[0])
        };
        void Run() => Execute(Input(), options, Map(Stage.Project), digest =>
        {
            Visit(Stage.Decide, digest[0]);
            return 1;
        }, Map(Stage.Transform), (_, bytes) =>
        {
            Visit(Stage.Commit, bytes[0]);
            return 0;
        }, cancel.Token);

        if (fault) Check(ReferenceEquals(Throws<IOException>(Run), error), "Lost original callback fault");
        else Check(Throws<OperationCanceledException>(Run).CancellationToken == cancel.Token, "Wrong cancel token");
        Check(disposed, "Source was not disposed");

        var expected = new List<(Stage, int)>();
        foreach (var at in new[] { Stage.Pull, Stage.Project, Stage.Decide, Stage.Transform })
            for (int i = 0; i < 3; i++) expected.Add((at, i));
        for (int i = 0; i < 3; i++)
        {
            expected.Add((Stage.Commit, i));
            expected.Add((Stage.Receipt, i));
        }
        // A callback that cancels but returns its receipt has committed this item.
        int count = expected.IndexOf((stage, 1)) + 1;
        if (stage == Stage.Commit && !fault) count++;
        Check(observed.SequenceEqual(expected.Take(count)),
            $"Unexpected callback sequence for {stage}, fault={fault}: {string.Join(", ", observed)}");
    }

    private static void DecisionBoundary(bool rolling, bool decisionsOnly, bool cancel)
    {
        using var stop = new CancellationTokenSource();
        var calls = new List<string>();
        IEnumerable<byte[]> Input()
        {
            try
            {
                yield return [1];
                calls.Add("advance");
            }
            finally { calls.Add("dispose"); }
        }

        int Decide(ReadOnlySpan<byte> bytes)
        {
            calls.Add("decide");
            if (cancel) stop.Cancel();
            return bytes[0];
        }

        int Classify(int value)
        {
            calls.Add("classify");
            return value;
        }

        var options = Options with
        {
            Workers = 1, Window = 1, Rolling = rolling,
            Observe = (_, _, _) => calls.Add("receipt")
        };
        BufferOperation Kernel(string phase) => Copy with
        {
            Invoke = (input, output) => { calls.Add(phase); return Copy.Invoke(input, output); }
        };
        void Run()
        {
            if (decisionsOnly)
                OrderedStream.Decisions(Input(), options, Kernel("project"), Decide, Classify, stop.Token);
            else
                OrderedStream.Execute(Input(), options, Kernel("project"), Decide, Kernel("transform"),
                    (_, _) => { calls.Add("commit"); return 1; }, Classify, stop.Token);
        }

        if (cancel)
            Check(Throws<OperationCanceledException>(Run).CancellationToken == stop.Token, "Wrong decision token");
        else Run();
        string[] expected = cancel ? ["project", "decide", "dispose"] : decisionsOnly
            ? ["project", "decide", "classify", "receipt", "advance", "dispose"]
            : ["project", "decide", "classify", "transform", "commit", "receipt", "advance", "dispose"];
        Check(calls.SequenceEqual(expected),
            $"Decision callbacks rolling={rolling}, decisionsOnly={decisionsOnly}, cancel={cancel}: {string.Join(", ", calls)}");
    }

    private enum Exit { Success, Fault, Cancel }

    // Hold one admitted kernel while another returns, faults or cancels.
    // The watchdog only catches stalls. No inference depends on elapsed time.
    private static async Task<StreamReport?> Drain(bool project, Exit mode, bool holdHelper)
    {
        using var policy = CpuExecution.Limit(2);
        using var cancel = new CancellationTokenSource();
        using var entered = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(15);
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("parallel kernel failure");
        int active = 0, finished = 0, onExit = -1, commits = 0, caller = 0;

        int Gate(ReadOnlySpan<byte> input, Span<byte> output)
        {
            byte key = input[0];
            bool hold = (Environment.CurrentManagedThreadId != caller) == holdHelper;
            int concurrent = Interlocked.Increment(ref active);
            try
            {
                Check(concurrent <= 2, "Shared CPU limit exceeded");
                Check(output[0] == 0, "Lease exposed stale contents");
                output[0] = (byte)(input[0] + 31);
                entered.Signal();
                Check(entered.Wait(timeout), "Did not admit a second kernel");
                if (hold)
                {
                    Check(release.Wait(timeout), "Held kernel was never released");
                    Check(input[0] == key && output[0] == key + 31, "Lease recycled before callback returned");
                }
                else
                {
                    if (mode == Exit.Cancel) cancel.Cancel();
                    if (mode == Exit.Fault) throw failure;
                }
                return Copy.Invoke(input, output);
            }
            finally
            {
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref finished);
                if (!hold) signal.TrySetResult();
            }
        }

        var gated = Copy with { Invoke = Gate };
        var run = Task.Run(() =>
        {
            try
            {
                caller = Environment.CurrentManagedThreadId;
                return Execute([[0], [1]], Options, project ? gated : Copy, _ => 1, project ? Copy : gated,
                    (_, data) =>
                    {
                        Check(data[0] == commits, "Out-of-order sink");
                        return ++commits;
                    }, cancel.Token);
            }
            finally { onExit = Volatile.Read(ref finished); }
        });

        try
        {
            await Task.WhenAny(signal.Task, run).WaitAsync(timeout);
            Check(signal.Task.IsCompleted && !run.IsCompleted && Volatile.Read(ref active) == 1 && commits == 0,
                "Scope escaped or committed while a kernel was held");
            // The supervisor inherits the same policy. Its own caller may work,
            // but the one extra permit is still reserved by the held map.
            var sibling = Execute([[2], [3]], Options);
            Check(sibling.Queued == 0, "Shared helper permit was reused before drain");
        }
        finally { release.Set(); }

        StreamReport? report = null;
        try { report = await run.WaitAsync(timeout); }
        catch (IOException e) when (mode == Exit.Fault && ReferenceEquals(e, failure)) { }
        catch (OperationCanceledException e) when (mode == Exit.Cancel && e.CancellationToken == cancel.Token) { }
        Check(active == 0 && onExit == 2, "Scope returned before both kernels drained");
        if (mode == Exit.Success)
            Check(report is { PeakWorkers: 2, Queued: > 0, Count: 2 } && commits == 2, "Incorrect fork accounting");
        else Check(report == null && commits == 0, "Failed or canceled window was committed");
        var next = Execute([[2], [3]], Options);
        Check(next.Queued > 0, "Helper permit leaked across windows or invocations");
        return report;
    }
}
