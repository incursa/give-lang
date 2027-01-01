// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace Monad.WritePilot;

internal static class Program
{
    private const string Raw = "  Oslo \n\n Zürich\nOslo \n";
    private const string Normalized = "Oslo\nZürich";
    private static readonly Guid LostReplyKey = new("2a675ced-a555-4e17-9280-db36b6481c44");
    private static readonly string Spool = Path.Combine(AppContext.BaseDirectory, "spool");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task Main(string[] args)
    {
        // run.sh creates this private directory next to the temporary host.
        Check(Directory.Exists(Spool), "Run sh Experiments/WritePilot/run.sh.");
        if (args is ["exercise"])
        {
            Check(!Directory.EnumerateFileSystemEntries(Spool).Any(), "Expected a fresh spool.");
            await Retry();
            await PreparationFailure();
            await IncompleteRecord();
            await Stop(Boundary.Prepared);
            await Stop(Boundary.Published);
            await Race(competing: false);
            await Race(competing: true);
            await ProcessRace();
            await LoseReply();
        }
        else if (args is ["contend", var key, var input])
        {
            await Contend(new(Guid.ParseExact(key, "N"), input));
            return; // Other contenders may still own staging directories.
        }
        else if (args is ["recover"]) await Recover();
        else throw new ArgumentException("Run sh Experiments/WritePilot/run.sh.");
        Check(!Directory.EnumerateDirectories(Spool, "*.pending").Any(), "Staging data leaked.");
    }

    private static async Task Retry()
    {
        var store = new DispatchStore(Spool);
        var key = Guid.NewGuid();
        var first = new WritePlan(key, Raw);
        Check(first.Payload.SequenceEqual("Oslo\nZürich"u8), "Compiled plan returned unexpected bytes.");
        Check(store.Inspect(first) == Observation.Missing, "Planning published a file.");
        Check(await store.CommitAsync(first) == Outcome.Committed, "First commit failed.");
        Check(await store.CommitAsync(new(key, Normalized)) == Outcome.Replay, "Equivalent plan failed to replay.");
        Check(await store.CommitAsync(new(key, "Oslo\nZürich!")) == Outcome.Conflict, "Key reuse changed payload.");
        Check(store.Inspect(first) == Observation.Match, "Conflict overwrote the original.");
        Check(await store.CommitAsync(new(Guid.NewGuid(), Raw)) == Outcome.Committed, "Keys were conflated.");
        Console.WriteLine("PASS compiled UTF-8 plan, replay, key conflict and independent key");
    }

    private static async Task PreparationFailure()
    {
        var store = new DispatchStore(Spool);
        var plan = new WritePlan(Guid.NewGuid(), Raw);
        var error = new IOException("preparation interrupted");
        try
        {
            await store.CommitAsync(plan, checkpoint: _ => throw error);
            throw new InvalidOperationException("Preparation fault was swallowed.");
        }
        catch (IOException e) when (ReferenceEquals(error, e)) { }
        Check(store.Inspect(plan) == Observation.Missing, "Failed preparation committed.");
        Check(!Directory.EnumerateDirectories(Spool, "*.pending").Any(), "Failed preparation leaked staging.");
        Check(await store.CommitAsync(plan) == Outcome.Committed, "Retry after preparation fault failed.");
        Console.WriteLine("PASS precommit failure cleaned up, retry committed");
    }

    private static async Task IncompleteRecord()
    {
        var plan = new WritePlan(Guid.NewGuid(), Raw);
        var store = new DispatchStore(Spool);
        var record = Directory.CreateDirectory(Path.Combine(Spool, $"{plan.Key:N}.dispatch"));
        string marker = Path.Combine(record.FullName, "other");
        File.WriteAllText(marker, "preserve");
        Check(store.Inspect(plan) == Observation.Unavailable, "Incomplete entry treated as missing.");
        Check(await store.CommitAsync(plan) == Outcome.Uncertain, "Unverifiable record accepted.");
        Check(File.ReadAllText(marker) == "preserve" && store.Inspect(plan) == Observation.Unavailable,
            "Unverifiable record overwritten.");
        Console.WriteLine("PASS incomplete record preserved for reconciliation");
    }

    private static async Task Stop(Boundary at)
    {
        using var stop = new CancellationTokenSource();
        var store = new DispatchStore(Spool);
        var plan = new WritePlan(Guid.NewGuid(), Raw);
        var reached = Gate();
        var release = Gate();
        Task Pause(Boundary phase)
        {
            if (phase != at) return Task.CompletedTask;
            reached.SetResult();
            return release.Task;
        }

        bool before = at == Boundary.Prepared;
        var attempt = store.CommitAsync(plan, stop.Token, Pause);
        try
        {
            await reached.Task.WaitAsync(Limit);
            Check(!attempt.IsCompleted, "Reply escaped the checkpoint.");
            Check(store.Inspect(plan) == (before ? Observation.Missing : Observation.Match), "Wrong visible state.");
            if (before)
            {
                var staged = Directory.EnumerateDirectories(Spool, "*.pending").Single();
                Check(plan.Payload.SequenceEqual(File.ReadAllBytes(Path.Combine(staged, "payload"))), "Incomplete staging file.");
            }
            stop.Cancel();
        }
        finally { release.TrySetResult(); }

        Check(await attempt.WaitAsync(Limit) == (before ? Outcome.Stopped : Outcome.Committed), "Wrong stop outcome.");
        Check(store.Inspect(plan) == (before ? Observation.Missing : Observation.Match), "Stop changed visibility.");
        Check(await store.CommitAsync(plan) == (before ? Outcome.Committed : Outcome.Replay), "Wrong retry after stop.");
        Console.WriteLine($"PASS stop at {at}, retry {(before ? "committed" : "replayed")}");
    }

    private static async Task Race(bool competing)
    {
        const int count = 8;
        var key = Guid.NewGuid();
        var release = Gate();
        int staged = 0, published = 0;
        Task Rendezvous(Boundary phase)
        {
            if (phase == Boundary.Prepared)
            {
                Interlocked.Increment(ref staged);
                return release.Task;
            }
            Interlocked.Increment(ref published);
            return Task.CompletedTask;
        }
        var plans = Enumerable.Range(0, count)
            .Select(i => new WritePlan(key, competing && i % 2 != 0 ? "Tokyo" : Raw)).ToArray();
        var attempts = plans.Select(p => new DispatchStore(Spool).CommitAsync(p, checkpoint: Rendezvous)).ToArray();
        try
        {
            Check(staged == count && attempts.All(t => !t.IsCompleted), "All contenders must reach the barrier.");
            Check(Directory.EnumerateDirectories(Spool, "*.pending").Count() == count, "Missing staging file.");
            Check(new DispatchStore(Spool).Inspect(plans[0]) == Observation.Missing, "Early publication.");
        }
        finally { release.TrySetResult(); }

        var results = await Task.WhenAll(attempts).WaitAsync(Limit);
        Check(published == 1, "Expected exactly one publication.");
        VerifyRace(plans, results, "tasks");
    }

    private static async Task Contend(WritePlan plan)
    {
        var result = await new DispatchStore(Spool).CommitAsync(plan, checkpoint: async phase =>
        {
            if (phase != Boundary.Prepared) return;
            Console.WriteLine("ready");
            Check(await Console.In.ReadLineAsync() == "go", "Missing release.");
        });
        Console.WriteLine(result);
    }

    private static async Task ProcessRace()
    {
        var key = Guid.NewGuid();
        string[] inputs = [Raw, "Tokyo", "Tokyo", Raw];
        int ready = 0;
        var release = Gate();

        async Task<Outcome> Run(string input)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(Program).Assembly.Location, "contend", key.ToString("N"), input },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Child failed to start.");
            using var channel = child.StandardInput;
            Check(await child.StandardOutput.ReadLineAsync().WaitAsync(Limit) == "ready", "Child did not prepare.");
            if (Interlocked.Increment(ref ready) == inputs.Length) release.SetResult();
            await release.Task.WaitAsync(Limit);
            await channel.WriteLineAsync("go");
            string? reply = await child.StandardOutput.ReadLineAsync().WaitAsync(Limit);
            await child.WaitForExitAsync().WaitAsync(Limit);
            Check(child.ExitCode == 0 && reply != null, "Child failed to settle.");
            return Enum.Parse<Outcome>(reply!);
        }

        var results = await Task.WhenAll(inputs.Select(Run));
        VerifyRace([.. inputs.Select(input => new WritePlan(key, input))], results, "processes");
    }

    private static void VerifyRace(WritePlan[] plans, Outcome[] results, string kind)
    {
        int count = plans.Length;
        int winner = Enumerable.Range(0, count).Single(i => results[i] == Outcome.Committed);
        var reopened = new DispatchStore(Spool);
        Check(reopened.Inspect(plans[winner]) == Observation.Match, "Winner's file changed.");
        for (int i = 0; i < count; i++)
        {
            if (i == winner) continue;
            bool same = plans[i].Payload.SequenceEqual(plans[winner].Payload);
            Check(results[i] == (same ? Outcome.Replay : Outcome.Conflict), "Incorrect concurrent result.");
        }
        Console.WriteLine($"PASS {count} {kind}, committed=1 replay={results.Count(r => r == Outcome.Replay)} " +
            $"conflict={results.Count(r => r == Outcome.Conflict)}");
    }

    private static async Task LoseReply()
    {
        var plan = new WritePlan(LostReplyKey, Raw);
        var result = await new DispatchStore(Spool).CommitAsync(plan, checkpoint: phase =>
            phase == Boundary.Published ? Task.FromException(new IOException("reply lost")) : Task.CompletedTask);
        Check(result == Outcome.Uncertain, "Lost acknowledgement reported certainty.");
        Console.WriteLine("PASS acknowledgement lost after publication, outcome uncertain");
    }

    private static async Task Recover()
    {
        var store = new DispatchStore(Spool);
        var plan = new WritePlan(LostReplyKey, Raw);
        Check(store.Inspect(plan) == Observation.Match, "Fresh process could not reconcile the key.");
        Check(await store.CommitAsync(plan) == Outcome.Replay, "Recovery wrote a second time.");
        Check(await store.CommitAsync(new(LostReplyKey, "Tokyo")) == Outcome.Conflict, "Recovery replaced the key.");
        Check(store.Inspect(plan) == Observation.Match, "Recovery corrupted the dispatch.");
        Console.WriteLine("PASS new process reconciled stored bytes, replayed and refused replacement");
    }
}
