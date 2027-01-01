// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using static AttemptAction;

// Each FencedStore owns its queue and cached state. The only coordination
// between connections is the adapter's conditional install in a shared ledger.
internal static class DisputedReceipts
{
    private enum Rival { Matching, Changed, Cancelled }
    private sealed class LostReply : IOException;

    internal static async Task Test()
    {
        var root = Directory.CreateTempSubdirectory("give-receipts-");
        try
        {
            await DamagedStage(Path.Combine(root.FullName, "damage"));
            await MissingReceipt(Path.Combine(root.FullName, "warm"), staged: false);
            await MissingReceipt(Path.Combine(root.FullName, "staged"), staged: true);
            await Race(Path.Combine(root.FullName, "matching"), Rival.Matching);
            await Race(Path.Combine(root.FullName, "changed"), Rival.Changed);
            await Race(Path.Combine(root.FullName, "cancelled"), Rival.Cancelled);
            await Race(Path.Combine(root.FullName, "rejected"), Rival.Changed, stale: true);
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("PASS independent receipt stores, lost acceptance and rejection, " +
            "matching retry, disputed payload, cancellation, damaged stage, missing receipt and cold replay");
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Disputed receipt " + reason);
    }

    private static async Task Reject<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static async Task Race(string path, Rival rival, bool stale = false)
    {
        const string key = "job-42";
        const string schema = "give.attempt-receipt.v1";
        var start = new AttemptCommand(key, "start", Start, 0, 0);
        var original = new AttemptCommand(key, "send", Finish, stale ? 0 : 1, 1, "rows=42");
        var correction = original with { ExpectedVersion = 1, Output = "rows=43" };
        var contender = rival == Rival.Matching ? original : correction;
        var running = new AttemptState(2, 1, 1);
        var complete = new AttemptState(3, 2, 1);
        var policy = new FencedPolicy();
        var initial = new Receipt(schema, policy.Pin, 1, start, new(true, running, false));
        var committed = new Receipt(schema, policy.Pin, 2, original,
            new(!stale, stale ? running : complete, !stale));
        var snapshot = new StoreView(committed.Decision.Next, 2, stale ? null : "rows=42");
        var observer = new FencedStore(path, policy);
        Check(await observer.Apply(start) == initial, "initial state");

        int stages = 0, commits = 0;
        using var stop = new CancellationTokenSource();
        var sender = new FencedStore(path, new(), afterCommit: receipt =>
        {
            Check(++commits == 1 && receipt == committed, "unexpected commit");
            throw new LostReply();
        });
        var other = new FencedStore(path, new(), beforeCommit: async (candidate, token) =>
        {
            // This connection has already flushed its proposed sequence 2.
            // The independent sender installs its own sequence 2 first.
            Check(++stages == 1 && candidate == new Receipt(schema, policy.Pin, 2, contender,
                new(true, complete, true)), "unexpected contender");
            Check(await sender.View(key, token) == new StoreView(running, 1, null), "pending output visible");
            await Reject<LostReply>(() => sender.Apply(original, token));
            string ledger = Directory.GetDirectories(path).Single();
            var pending = Directory.GetFiles(ledger, "*.pending").Single();
            Check(JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(pending), FencedStore.Json) == candidate,
                "wrong in-flight receipt");
            Check(await observer.View(key, token) == snapshot, "observer missed commit after reply loss");
            Check(await new FencedStore(path, new()).View(key, token) == snapshot, "cold read during staging");
            if (rival == Rival.Cancelled) stop.Cancel();
        }, afterCommit: _ => throw new Exception("Contender published twice"));

        Task<Receipt> Compete() => other.Apply(contender, stop.Token);
        if (rival == Rival.Matching) Check(await Compete() == committed, "matching reply");
        else if (rival == Rival.Cancelled) await Reject<OperationCanceledException>(Compete);
        else await Reject<ReusedRequestException>(Compete);
        Check(other.Conflicts == (rival == Rival.Cancelled ? 0 : 1) && sender.Conflicts == 0,
            "unexpected install conflicts");
        Check(await other.View(key) == snapshot && await sender.View(key) == snapshot, "divergent caches");
        Check(await other.Apply(original) == committed && await sender.Apply(original) == committed &&
            stages == 1 && commits == 1, "replay repeated work");
        Inspect(path, initial, committed);

        // A failed acknowledgement can also hide a committed rejection.
        // Reusing its ID cannot correct it. Use a fresh ID for the current worker.
        var next = correction with { Id = "revision" };
        var third = new Receipt(schema, policy.Pin, 3, next, new(stale, complete, stale));
        Check(await observer.Apply(next) == third, "later request");
        var cold = new FencedStore(path, new(), beforeCommit: (_, _) =>
            throw new Exception("Cold retry tried to stage a write"));
        await Reject<ReusedRequestException>(() => cold.Apply(correction));
        Check(await cold.Apply(original) == committed, "original decision changed on reload");
        var final = new StoreView(complete, 3, stale ? "rows=43" : "rows=42");
        foreach (var store in new[] { sender, other, observer, cold })
            Check(await store.View(key) == final, "final view");
        Inspect(path, initial, committed, third);
    }

    // A lagging connection may have opened before either new receipt existed.
    // Withhold the unacknowledged finish while a later rejection is still on disk.
    private static async Task MissingReceipt(string path, bool staged)
    {
        const string key = "invoice";
        var policy = new FencedPolicy();
        var warm = new FencedStore(path, policy);
        var start = await warm.Apply(new(key, "begin", Start, 0, 0));
        var sent = new AttemptCommand(key, "send", Finish, 1, 1, "rows=42");
        var changed = sent with { Output = "rows=43" };
        var sender = new FencedStore(path, policy, afterCommit: _ => throw new LostReply());
        var peer = new FencedStore(path, policy);
        string ledger = Directory.GetDirectories(path).Single();
        string missing = Path.Combine(ledger, "0000000000000002.json");
        string held = Path.Combine(path, "withheld");

        async Task Advance()
        {
            await Reject<LostReply>(() => sender.Apply(sent));
            var late = await peer.Apply(new(key, "late", Fail, 2, 1));
            Check(late.Sequence == 3 && !late.Decision.Accepted, "expected a settled successor");
            File.Move(missing, held);
        }

        int stages = 0;
        var rival = new FencedStore(path, policy, beforeCommit: async (_, _) =>
        {
            stages++;
            if (staged) await Advance();
        });
        Check(await rival.View(key) == new StoreView(new(2, 1, 1), 1, null), "initial snapshot");
        if (!staged) await Advance();
        await Reject<InvalidDataException>(() => rival.Apply(changed));
        Check(stages == (staged ? 1 : 0) && !File.Exists(missing) &&
            !Directory.EnumerateFiles(ledger, "*.pending").Any(), "filled a hole or leaked a stage");
        var cold = new FencedStore(path, policy);
        foreach (var reader in new[] { warm, peer, sender, rival, cold })
            await Reject<InvalidDataException>(() => reader.View(key));

        File.Move(held, missing);
        var final = new StoreView(new(3, 2, 1), 3, "rows=42");
        foreach (var reader in new[] { warm, peer, sender, rival, cold })
        {
            Check(await reader.View(key) == final, "restored view");
            await Reject<ReusedRequestException>(() => reader.Apply(changed));
            var replay = await reader.Apply(sent);
            Check(replay.Sequence == 2 && replay.Input == sent && replay.Publication == "rows=42", "restored reply");
        }
        Check(await cold.Apply(start.Input) == start && Directory.GetFiles(ledger).Length == 3, "restored history");
    }

    // Corrupt only the private staging file, leaving committed history intact.
    // An equal-length output substitution still passes the transition policy.
    private static async Task DamagedStage(string path)
    {
        const string key = "report";
        var policy = new FencedPolicy();
        var warm = new FencedStore(path, policy);
        var start = await warm.Apply(new(key, "run", Start, 0, 0));
        var running = new StoreView(new(2, 1, 1), 1, null);
        string prefix = new('x', 4089);
        var send = new AttemptCommand(key, "send", Finish, 1, 1, prefix + "rows=42");
        var changed = send with { Output = prefix + "rows=43" };
        int stages = 0, commits = 0;
        var writer = new FencedStore(path, policy, beforeCommit: async (candidate, token) =>
        {
            Check(candidate.Sequence == 2 && candidate.Input == send, "damaged stage consumed the ID");
            string file = Directory.EnumerateFiles(path, "*.pending", SearchOption.AllDirectories).Single();
            if (++stages == 1)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(candidate with { Input = changed }, FencedStore.Json);
                Check(bytes.Length == new FileInfo(file).Length, "expected equal-length substitution");
                File.WriteAllBytes(file, bytes);
            }
            else if (stages == 2) File.WriteAllBytes(file, []);
            Check(await warm.View(key, token) == running &&
                await new FencedStore(path, policy).View(key, token) == running, "stage visible before commit");
        }, afterCommit: _ => { commits++; throw new LostReply(); });

        for (int i = 0; i < 2; i++)
        {
            await Reject<InvalidDataException>(() => writer.Apply(send));
            Check(commits == 0 && await writer.View(key) == running && await writer.Apply(start.Input) == start,
                "failed stage changed caller history");
            Inspect(path, start);
        }

        await Reject<LostReply>(() => writer.Apply(send));
        var expected = new StoreView(new(3, 2, 1), 2, send.Output);
        var finish = new Receipt(start.Schema, policy.Pin, 2, send, new(true, expected.Current, true));
        foreach (var peer in new[] { writer, warm, new FencedStore(path, policy) })
        {
            Check(await peer.View(key) == expected && await peer.Apply(send) == finish &&
                await peer.Apply(start.Input) == start, "divergent reply after recovery");
            await Reject<ReusedRequestException>(() => peer.Apply(changed));
        }
        Check(stages == 3 && commits == 1, "duplicate publication");
        Inspect(path, start, finish);
    }

    private static void Inspect(string path, params Receipt[] expected)
    {
        // View reports only the latest output. Inspect every installed receipt
        // to rule out duplicate publication and abandoned stage files.
        string ledger = Directory.GetDirectories(path).Single();
        Check(Directory.GetFiles(ledger).Length == expected.Length, "unexpected ledger files");
        foreach (var receipt in expected)
        {
            string name = FormattableString.Invariant($"{receipt.Sequence:D16}.json");
            var bytes = File.ReadAllBytes(Path.Combine(ledger, name));
            Check(JsonSerializer.Deserialize<Receipt>(bytes, FencedStore.Json) == receipt, "file " + name);
        }
    }
}
