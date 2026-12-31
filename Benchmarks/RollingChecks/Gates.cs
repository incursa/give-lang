using System.Text.Json;
using Monad.Runtime;

namespace RollingChecks;

internal static partial class Program
{
    private enum Scenario { Windowed, Refill, CommitFault, CommitCancel, TransformFault }

    private static async Task<object> Probe(int width, Scenario scenario)
    {
        // Rolling reserves the caller for ordered work. Two helpers must be
        // able to enter the first two transformations at the same time.
        using var budget = CpuExecution.Limit(3);
        using var cancel = new CancellationTokenSource();
        using var laterEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watchdog = TimeSpan.FromSeconds(15);
        var checkpoint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new IOException(scenario.ToString());
        bool rolling = scenario != Scenario.Windowed;
        int pulls = 0, commits = 0, receipts = 0, finished = 0, drained = 0;
        bool disposed = false, refillDuringHold = false, commitDuringHold = false;

        IEnumerable<byte[]> Source()
        {
            try
            {
                for (byte i = 0; i < width + 3; i++)
                {
                    Check(pulls - receipts < width, "Reused credit before a receipt.");
                    pulls++;
                    yield return [i];
                }
            }
            finally { disposed = true; }
        }

        int Project(ReadOnlySpan<byte> raw, Span<byte> target)
        {
            int n = Copy.Invoke(raw, target);
            // Witness real work on the replacement item, beyond MoveNext.
            if (raw[0] == width)
            {
                refillDuringHold = laterEntered.IsSet && !release.IsSet;
                checkpoint.TrySetResult();
            }
            return n;
        }

        int Transform(ReadOnlySpan<byte> raw, Span<byte> target)
        {
            byte key = raw[0];
            target[0] = key;
            if (key == 0)
            {
                Check(laterEntered.Wait(watchdog), "Second transform never entered.");
                if (!rolling) checkpoint.TrySetResult();
            }
            if (key == 1)
            {
                laterEntered.Set();
                try
                {
                    Check(release.Wait(watchdog), "No progress during the held transformation.");
                    Check(raw[0] == key && target[0] == key, "Recycled a live buffer.");
                    if (scenario == Scenario.TransformFault) throw fault;
                }
                finally { Volatile.Write(ref finished, 1); }
            }
            return 1;
        }

        int Commit(int tag, ReadOnlySpan<byte> bytes)
        {
            Check(tag == 1 && bytes[0] == commits, "A later item passed the head.");
            if (commits == 0)
            {
                commitDuringHold = laterEntered.IsSet && !release.IsSet;
                if (scenario == Scenario.CommitFault)
                {
                    checkpoint.TrySetResult();
                    throw fault;
                }
                if (scenario == Scenario.CommitCancel) cancel.Cancel();
            }
            return ++commits;
        }
        var options = new StreamOptions(3, width, 100, 1, 33L * width, 0)
        {
            Rolling = rolling,
            Observe = (_, _, bytes) =>
            {
                Check(bytes[0] == receipts++ && commits == receipts, "Receipt order changed.");
                if (scenario == Scenario.CommitCancel) checkpoint.TrySetResult();
            }
        };
        var run = Task.Run(() =>
        {
            try
            {
                return OrderedStream.Run(Source(), options, Copy with { Invoke = Project }, _ => 1,
                    Copy with { Invoke = Transform },
                    Commit, false, cancel.Token);
            }
            finally { drained = Volatile.Read(ref finished); }
        });

        int heldPulls, heldCommits, heldReceipts;
        try
        {
            await Task.WhenAny(checkpoint.Task, run).WaitAsync(watchdog);
            if (run.IsCompleted) await run;
            Check(checkpoint.Task.IsCompleted && !run.IsCompleted && laterEntered.IsSet && finished == 0,
                $"Scope escaped before the {scenario} checkpoint.");
            heldPulls = pulls;
            heldCommits = commits;
            heldReceipts = receipts;
        }
        finally { release.Set(); }

        StreamReport? report = null;
        try { report = await run.WaitAsync(watchdog); }
        catch (IOException e) when (scenario is Scenario.TransformFault or Scenario.CommitFault &&
            ReferenceEquals(e, fault)) { }
        catch (OperationCanceledException e) when (scenario == Scenario.CommitCancel &&
            e.CancellationToken == cancel.Token) { }

        Check(disposed && drained == 1 && receipts == commits, "Missing disposal, receipt or drain.");
        bool refill = scenario is Scenario.Refill or Scenario.TransformFault;
        Check(refillDuringHold == refill && (refill ? heldPulls == width + 1 : heldPulls <= width),
            "Unexpected refill boundary.");
        int head = scenario is Scenario.Windowed or Scenario.CommitFault ? 0 : 1;
        Check(commitDuringHold == rolling && heldCommits == head && heldReceipts == head,
            "Wrong visible prefix during hold.");
        if (scenario is Scenario.Windowed or Scenario.Refill)
        {
            Check(report is { Queued: > 0 } && report.PeakWorkers <= 3 && commits == width + 3 &&
                report.LastReceipt == commits && report.Count == commits && report.PeakItems == width,
                "Incorrect success report or prefix.");
        }
        else Check(report == null && commits == head && pulls == heldPulls, "Work continued after stop.");

        // Nothing held by this invocation may consume the next invocation's budget.
        var next = OrderedStream.Run([[1], [2]], options with { Observe = null }, Copy, _ => 1,
            Copy, (_, _) => 0, false);
        Check(next.Queued > 0, "Helper permits unavailable after drain.");
        return new { width, mode = scenario.ToString(), heldPulls, heldCommits, heldReceipts,
            refillDuringHold, drained, commits, report?.Queued, report?.PeakWorkers };
    }

    public static async Task Main()
    {
        Preflight();
        Ownership();
        var gates = new List<object>();
        foreach (int width in new[] { 2, 4 })
        foreach (var scenario in Enum.GetValues<Scenario>()) gates.Add(await Probe(width, scenario));
        var bounds = new[]
        {
            Limits(1, 2, 8, 160), Limits(2, 1, 8, 160),
            Limits(2, 2, 8, 160), Limits(4, 2, 100, 74), Limits(4, 4, 100, 160)
        };
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, gates, bounds },
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
