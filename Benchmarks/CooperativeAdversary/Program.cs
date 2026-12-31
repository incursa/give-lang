using System.Text.Json;
using Monad.Runtime;

namespace CooperativeAdversary;

internal static class Program
{
    private enum Stop { None, CallerKernel, Commit, CancelInCommit, Receipt, RefillProject, HeldKernel, CancelAfterRefill }
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);
    private static readonly BufferOperation Copy = new(1, 0, 1, (raw, dest) => { dest[0] = raw[0]; return 1; });

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Wait(ManualResetEventSlim gate, string phase) =>
        Check(gate.Wait(Timeout), $"Stalled waiting for {phase}");

    private static StreamReport Sibling() =>
        OrderedStream.Run([[7], [8]], new StreamOptions(8, 2, 2, 1, 66, 0)
        { Rolling = true, Cooperative = true }, Copy, _ => 1, Copy, (_, _) => 1, false);

    private static void CheckDisposed(StreamInput item)
    {
        try { _ = item.Span.Length; }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("Unreleased input");
    }

    private static object Probe(Stop stop, bool owned)
    {
        using var limit = CpuExecution.Limit(2);
        using var cancel = new CancellationTokenSource();
        using var helperProject = new ManualResetEventSlim();
        using var callerProject = new ManualResetEventSlim();
        using var thirdProject = new ManualResetEventSlim();
        using var callerTransform = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var checkpoint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var fault = new IOException(stop.ToString());
        int coordinator = 0, helper = 0, pulls = 0, decisions = 0, commits = 0, receipts = 0;
        int attempts = 0, exited = 0, drained = 0;
        bool disposed = false;
        var leases = new List<StreamInput>();
        int[] projected = new int[4], transformed = new int[4];

        void OnCaller() => Check(Environment.CurrentManagedThreadId == coordinator, "Unexpected caller thread");
        void OnHelper() => Check(Environment.CurrentManagedThreadId == helper && helper != coordinator,
                                 "Unexpected helper thread");
        void Inject(Stop point)
        {
            if (stop != point) return;
            checkpoint.TrySetResult();
            throw fault;
        }

        IEnumerable<byte[]> Source()
        {
            try
            {
                for (byte i = 0; i < 4; i++)
                {
                    OnCaller();
                    // Keep the coordinator in the source until the helper owns P0.
                    if (i == 1) Wait(helperProject, "helper P0");
                    Check(pulls - receipts < 3, "Slot reused before receipt");
                    if (i == 3)
                    {
                        Check(receipts == 1 && held.IsSet && !release.IsSet, "Late refill");
                        if (owned) CheckDisposed(leases[0]);
                    }
                    pulls++;
                    yield return [i];
                }
            }
            finally { disposed = true; }
        }

        IEnumerable<StreamInput> Owned()
        {
            foreach (byte[] bytes in Source())
            {
                var item = StreamInput.Copy(bytes);
                leases.Add(item);
                yield return item;
            }
        }

        int Project(ReadOnlySpan<byte> raw, Span<byte> dest)
        {
            int i = raw[0];
            Check(Interlocked.Increment(ref projected[i]) == 1, "Repeated projection");
            switch (i)
            {
                case 0:
                    helper = Environment.CurrentManagedThreadId;
                    OnHelper();
                    helperProject.Set();
                    Wait(callerProject, "caller P1");
                    break;
                case 1:
                    OnCaller();
                    Check(pulls == 3, "Caller left source work pending");
                    callerProject.Set();
                    Wait(thirdProject, "helper P2");
                    break;
                case 2:
                    OnHelper();
                    thirdProject.Set();
                    Wait(callerTransform, "caller T0");
                    break;
                case 3:
                    OnCaller();
                    Check(receipts == 1 && !release.IsSet, "Replacement missed held interval");
                    Inject(Stop.RefillProject);
                    checkpoint.TrySetResult();
                    break;
            }
            dest[0] = (byte)(i + 8);
            return 1;
        }

        int Decide(ReadOnlySpan<byte> digest)
        {
            OnCaller();
            Check(digest[0] == 8 + decisions, "Out-of-order decision");
            return decisions++ < 2 ? 1 : 0;
        }

        int Transform(ReadOnlySpan<byte> raw, Span<byte> dest)
        {
            int i = raw[0];
            Check(i < 2 && Interlocked.Increment(ref transformed[i]) == 1, "Wrong transform demand");
            dest[0] = (byte)(i + 16);
            if (i == 0)
            {
                OnCaller();
                Check(decisions == 2, "Ordered decision work still pending");
                callerTransform.Set();
                Wait(held, "helper T1");
                Inject(Stop.CallerKernel);
            }
            else
            {
                OnHelper();
                held.Set();
                try
                {
                    Wait(release, "release of T1");
                    Check(raw[0] == 1 && dest[0] == 17, "Live slot recycled");
                    if (stop == Stop.HeldKernel) throw fault;
                }
                finally { Volatile.Write(ref exited, 1); }
            }
            return 1;
        }

        int Commit(int tag, ReadOnlySpan<byte> bytes)
        {
            OnCaller();
            attempts++;
            Check(tag == (commits < 2 ? 1 : 0) && bytes[0] == commits + (tag == 1 ? 16 : 8), "Wrong commit");
            if (commits == 0)
            {
                Check(held.IsSet && !release.IsSet, "Head committed outside held interval");
                Inject(Stop.Commit);
                if (stop == Stop.CancelInCommit) cancel.Cancel();
            }
            return 101 + commits++;
        }

        var options = new StreamOptions(2, 3, 3, 1, owned ? 144 : 99, 0)
        {
            Rolling = true, Cooperative = true,
            Observe = (length, tag, digest) =>
            {
                OnCaller();
                Check(length == 1 && tag == (receipts < 2 ? 1 : 0) && digest[0] == receipts + 8 &&
                      receipts + 1 == commits, "Wrong receipt");
                receipts++;
                Inject(Stop.Receipt);
                if (stop == Stop.CancelInCommit) checkpoint.TrySetResult();
            }
        };
        var project = Copy with { Invoke = Project };
        var transform = Copy with { Invoke = Transform };
        var execution = Task.Factory.StartNew(() =>
        {
            coordinator = Environment.CurrentManagedThreadId;
            try
            {
                return owned
                    ? OrderedStream.ExecuteOwned(Owned(), options, project,
                        Decide, transform, Commit, x => x, cancel.Token)
                    : OrderedStream.Run(Source(), options, project, Decide, transform, Commit, false, cancel.Token);
            }
            finally { drained = Volatile.Read(ref exited); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        bool refill = stop is Stop.None or Stop.RefillProject or Stop.HeldKernel or Stop.CancelAfterRefill;
        int prefix = stop is Stop.CallerKernel or Stop.Commit ? 0 : 1;
        int expectedAttempts = stop == Stop.CallerKernel ? 0 : 1;
        try
        {
            var first = Task.WhenAny(checkpoint.Task, execution).WaitAsync(Timeout).GetAwaiter().GetResult();
            if (first == execution) execution.GetAwaiter().GetResult();
            Check(held.IsSet && !execution.IsCompleted && exited == 0, "Scope escaped with a live kernel");
            Check(pulls == (refill ? 4 : 3) && commits == prefix && receipts == prefix &&
                  attempts == expectedAttempts, "Wrong visible prefix");
            Check(Sibling().Queued == 0, "Held helper did not consume the shared permit");
            if (stop == Stop.CancelAfterRefill) cancel.Cancel();
        }
        finally { release.Set(); }

        StreamReport? report = null;
        try { report = execution.WaitAsync(Timeout).GetAwaiter().GetResult(); }
        catch (IOException error) when (ReferenceEquals(error, fault)) { }
        catch (OperationCanceledException error) when (cancel.IsCancellationRequested &&
                                                       error.CancellationToken == cancel.Token) { }
        Check(drained == 1 && disposed && Sibling().Queued == 1, "Incomplete drain or leaked permit");
        foreach (var lease in leases) CheckDisposed(lease);
        if (stop == Stop.None)
        {
            Check(report is { Count: 4, Transformed: 2, LastReceipt: 104, PeakWorkers: 2, Queued: 1,
                              PeakItems: 3, PeakRawBytes: 3, InlineKernels: 3, DispatchedKernels: 3 } &&
                  report.PeakReservedBytes == options.ByteLimit, "Incorrect participation or credit report");
            Check(commits == 4 && attempts == 4 && decisions == 4 && receipts == 4, "Incomplete execution");
        }
        else
        {
            Check(report == null && commits == prefix && receipts == prefix && attempts == expectedAttempts &&
                  pulls == (refill ? 4 : 3), "Work continued after stop");
        }
        return new { owned, stop = stop.ToString(), pulls, attempts, commits, receipts, drained,
                     report?.PeakWorkers, report?.InlineKernels, report?.DispatchedKernels };
    }

    public static void Main()
    {
        var results = new List<object>();
        foreach (bool owned in new[] { false, true })
        foreach (var stop in Enum.GetValues<Stop>())
            results.Add(Probe(stop, owned));
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, results }, JsonSerializerOptions.Web));
    }
}
