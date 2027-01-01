// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.MapExecution;
using static AttemptAction;

internal static class FencedChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Fenced publication: " + reason);
    }

    private static async Task Reject<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal static async Task Serve(string directory)
    {
        var store = new FencedStore(directory, new());
        while (Console.ReadLine() is { } line)
        {
            try
            {
                if (line.Length > 65536) throw new InvalidDataException("Oversize request.");
                var input = JsonSerializer.Deserialize<AttemptCommand>(line, FencedStore.Json)
                    ?? throw new InvalidDataException("Missing request.");
                var receipt = await store.Apply(input);
                Console.WriteLine(JsonSerializer.Serialize(new { input.Id, receipt.Sequence, receipt.Decision,
                    receipt.Publication }, FencedStore.Json));
            }
            catch (Exception error) when (error is ReusedRequestException or JsonException or
                ContractException or InvalidDataException or OverflowException)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { failure = error.GetType().Name }));
            }
        }
    }

    internal static async Task Test()
    {
        var policy = new FencedPolicy();
        Decisions(policy);
        Directory.CreateDirectory("tmp");
        string path = Path.GetFullPath(Path.Combine("tmp", "attempts-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(path);
        try
        {
            await Race(path, policy);
            await Cancellation(path, policy);
            await Recovery(path, policy);
            Check(!Directory.EnumerateFiles(path, "*.pending", SearchOption.AllDirectories).Any(), "stage cleanup");
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    private static void Decisions(FencedPolicy policy)
    {
        int cases = 0;
        foreach (int state in Enumerable.Range(0, 4))
        foreach (AttemptAction operation in Enum.GetValues<AttemptAction>())
        foreach (long revision in new long[] { 6, 7, 8 })
        foreach (long attempt in operation == Start ? new long[] { 0 } : new long[] { 1, 2, 3 })
        {
            var snapshot = new AttemptState(state, 7, 2);
            var input = new AttemptCommand("k", "req", operation, revision, attempt);
            bool allowed = revision == 7 && (operation == Start ? state < 2 : state == 2 && attempt == 2);
            var expected = new AttemptDecision(allowed, !allowed ? snapshot :
                new(operation switch { Start => 2, Fail => 1, _ => 3 }, 8, operation == Start ? 3 : 2),
                allowed && operation == Finish);
            foreach (bool strict in new[] { true, false })
                Check(policy.Decide(snapshot, input, strict) == expected, $"{snapshot}, {input}");
            cases++;
        }
        foreach (bool strict in new[] { true, false })
        {
            var max = new AttemptState(1, long.MaxValue, 2);
            var request = new AttemptCommand("k", "req", Start, 0, 0);
            Check(policy.Decide(max, request, strict) == new AttemptDecision(false, max, false), "dormant overflow");
            try { policy.Decide(max, request with { ExpectedVersion = long.MaxValue }, strict); }
            catch (OverflowException) { continue; }
            throw new Exception("Missing version overflow.");
        }
        Console.WriteLine($"PASS {cases} fenced cases, both execution modes and checked overflow");
    }

    private static async Task Race(string path, FencedPolicy policy)
    {
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FencedStore(path, policy, async (receipt, token) =>
        {
            if (receipt.Input.Key == "race" && receipt.Sequence == 1)
            {
                holding.SetResult();
                await release.Task.WaitAsync(token);
            }
        });
        var second = new FencedStore(path, policy);
        var begin = new AttemptCommand("race", "slow", Start, 0, 0);
        var slow = first.Apply(begin);
        await holding.Task;
        try
        {
            Check((await second.View("race")).Receipts == 0, "uncommitted stage visible");
            var winner = await second.Apply(begin with { Id = "fast" });
            Check(winner.Decision.Accepted && winner.Sequence == 1, "winner");
            Check((await first.Apply(begin with { Key = "other" })).Decision.Accepted, "independent key");
        }
        finally { release.SetResult(); }
        var loser = await slow;
        Check(!loser.Decision.Accepted && loser.Sequence == 2 && first.Conflicts == 1, "lost conditional write");
        var state = await second.View("race");
        Check(state == new StoreView(new(2,1,1), 2, null), "competing start changed the winner");
        var finish = new AttemptCommand("race", "ok", Finish, 1, 1, "artifact");
        var retries = await Task.WhenAll(Enumerable.Range(0, 64).Select(i =>
            Task.Run(() => (i % 2 == 0 ? first : second).Apply(finish))));
        Check(retries.All(r => r == retries[0] && r.Sequence == 3 && r.Publication == "artifact"), "same-id replay");
        Check(await new FencedStore(path, policy).View("race") == new StoreView(new(3,2,1), 3, "artifact"), "reopen");
        Console.WriteLine("PASS two writers, conditional conflict and re-read, 64 matching retries, one published artifact");
    }

    private static async Task Cancellation(string path, FencedPolicy policy)
    {
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FencedStore(path, policy, async (receipt, token) =>
        {
            if (receipt.Input.Id == "active")
            {
                holding.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (receipt.Input.Id == "fail") throw new IOException("injected failure");
        });
        using var active = new CancellationTokenSource();
        using var queued = new CancellationTokenSource();
        var start = new AttemptCommand("cancel", "active", Start, 0, 0);
        var run = store.Apply(start, active.Token);
        await holding.Task;
        var next = store.Apply(start with { Id = "queued" }, queued.Token);
        Check(store.Waiting(start.Key) == 1, "caller did not queue");
        queued.Cancel();
        await Reject<OperationCanceledException>(() => next);
        active.Cancel();
        await Reject<OperationCanceledException>(() => run);
        await Reject<IOException>(() => store.Apply(start with { Id = "fail" }));
        await Reject<ContractException>(() => store.Apply(start with { ExpectedAttempt = 1 }));
        await Reject<InvalidDataException>(() => store.Apply(start with { Output = "bad" }));
        Check(await store.View("cancel") == new StoreView(new(0,0,0), 0, null), "failed work escaped");
        var retry = await new FencedStore(path, policy).Apply(start);
        Check(retry.Sequence == 1 && retry.Decision.Accepted, "safe retry after cancellation");
        Console.WriteLine("PASS cancellation while queued and staged, I/O failure and contract rejection leave no receipt");
    }

    private static async Task Recovery(string path, FencedPolicy policy)
    {
        var store = new FencedStore(path, policy);
        var start = new AttemptCommand("job", "begin", Start, 0, 0);
        var initial = await store.Apply(start);
        Check(initial.Decision.Accepted, "initial");
        Check((await store.Apply(new("job","fail",Fail,1,1))).Decision.Accepted, "fail first attempt");
        var second = await store.Apply(start with { Id = "restart", ExpectedVersion = 2 });
        Check(second.Decision.Next == new AttemptState(2,3,2), "new attempt and version");
        var stale = await store.Apply(new("job","stale", Finish,3,1,"wrong"));
        Check(!stale.Decision.Accepted && stale.Publication == null, "current version but old attempt");
        var finish = new AttemptCommand("job","finish",Finish,3,2,"report-42");
        using var lost = new CancellationTokenSource();
        var sender = new FencedStore(path, policy, afterCommit: _ =>
        {
            lost.Cancel();
            throw new IOException("lost commit acknowledgement");
        });
        await Reject<IOException>(() => sender.Apply(finish, lost.Token));
        var restarted = new FencedStore(path, policy);
        var replay = await restarted.Apply(finish);
        Check(replay.Publication == "report-42" && replay.Sequence == 5, "lost acknowledgement");
        Check(await restarted.Apply(start) == initial, "later version invalidated original receipt");
        await Reject<ReusedRequestException>(() => restarted.Apply(finish with { Output = "different" }));
        var late = await restarted.Apply(new("job","late",Fail,4,2));
        var reopen = await restarted.Apply(start with { Id = "again", ExpectedVersion = 4 });
        Check(!late.Decision.Accepted && !reopen.Decision.Accepted, "late failure reopened job");
        Check(await store.View("job") == new StoreView(new(3,4,2), 7, "report-42"), "publication lost");

        string ledger = Directory.EnumerateFiles(path, "0000000000000005.json", SearchOption.AllDirectories).Single();
        var original = File.ReadAllText(ledger);
        foreach (string invalid in new[] { "{", original.Replace(policy.Pin, "stale"),
            original.Replace("\"publish\":true", "\"publish\":false") })
        {
            Check(invalid != original, "invalid corruption control");
            File.WriteAllText(ledger, invalid);
            await Reject<InvalidDataException>(() => new FencedStore(path, policy).View("job"));
        }
        File.Delete(ledger);
        await Reject<InvalidDataException>(() => new FencedStore(path, policy).Apply(finish));
        File.WriteAllText(ledger, original);
        Check(await new FencedStore(path, policy).Apply(finish) == replay, "restored file");
        Console.WriteLine("PASS stale attempt and late fail rejected, lost acknowledgement replay, changed input and corrupt receipts rejected");
    }
}
