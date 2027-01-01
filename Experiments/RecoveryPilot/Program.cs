// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.RecoveryPilot;

internal static class Program
{
    private const string Source = " Oslo \n\n Zürich\nOslo\n";
    private static readonly byte[] Expected = "Oslo\nZürich"u8.ToArray();

    public static async Task Main(string[] args)
    {
        if (!Directory.Exists(Path.Combine(AppContext.BaseDirectory, "spool")))
            throw new InvalidOperationException("Run sh Experiments/RecoveryPilot/run.sh.");
        if (args is ["worker"])
        {
            var request = JsonSerializer.Deserialize<Request>(Console.ReadLine()!);
            Reply result;
            try { result = await Protocol.Execute(request ?? throw new InvalidDataException("No request.")); }
            catch (InvalidDataException) { result = new("Invalid"); }
            Console.WriteLine(JsonSerializer.Serialize(result));
            return;
        }
        if (args is not ["exercise"]) throw new ArgumentException("Expected exercise or worker.");
        foreach (string gate in new[] { "outbox.prepared", "outbox.published", "receiver.prepared",
            "receiver.published", "sender.received", "acks.prepared", "acks.published" })
            await Crash(gate);
        await Concurrent();
        await Conflict();
        await DamagedRecord();
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Request Submit(Guid session, Guid key, string? pause = null, string source = Source) =>
        new(session, "submit", Key: key, Source: source, Pause: pause);

    private static Store Inspect(Guid session, string name) => new(Protocol.Home(session), name);

    private static void Verify(Guid session, Guid key, Guid? original = null)
    {
        var pending = Inspect(session, "outbox").Records().Single();
        var delivered = Inspect(session, "receiver").Records().Single();
        var confirmed = Inspect(session, "acks").Records().Single();
        Check(pending.Key == key && pending.Bytes.AsSpan().SequenceEqual(Expected), "Changed plan or key.");
        Check(delivered.Matches(pending) && confirmed.Matches(pending) &&
            confirmed.Receipt != null && confirmed.Receipt == delivered.Receipt, "Mismatched receipt.");
        if (original != null) Check(original == confirmed.Receipt, "Receipt changed on retry.");
    }

    private static async Task Crash(string gate)
    {
        var session = Guid.NewGuid();
        var key = Guid.NewGuid();
        bool submitting = gate.StartsWith("outbox.", StringComparison.Ordinal);
        if (!submitting)
            Check((await Child.Call(Submit(session, key))).Status == "Committed", "Missing initial plan.");
        var interrupted = await Child.Call(submitting ? Submit(session, key, gate) :
            new(session, "recover", Pause: gate));
        bool receiverCrash = gate.StartsWith("receiver.", StringComparison.Ordinal);
        Check(interrupted.Status == (receiverCrash ? "Uncertain" : "Killed"), $"Missed checkpoint {gate}.");

        var outbox = Inspect(session, "outbox");
        var receiver = Inspect(session, "receiver");
        var acks = Inspect(session, "acks");
        bool delivered = gate is "receiver.published" or "sender.received" or "acks.prepared" or "acks.published";
        bool confirmed = gate == "acks.published";
        var original = receiver.Read(key)?.Receipt;
        Check((original != null) == delivered && (acks.Read(key) != null) == confirmed, "Wrong crash window.");
        if (gate.EndsWith(".prepared", StringComparison.Ordinal))
        {
            var staging = Inspect(session, gate.Split('.')[0]);
            Check(Directory.EnumerateDirectories(staging.Root, "*.pending").Count() == 1,
                "Expected uncommitted staging left by a killed child.");
        }

        if (gate == "outbox.prepared")
        {
            Check(!outbox.Records().Any() && await Child.Call(new(session, "recover")) == new Reply("Complete"),
                "A pending directory became a committed plan.");
            Check((await Child.Call(Submit(session, key))).Status == "Committed", "Caller retry failed.");
        }
        var recovery = await Child.Call(new(session, "recover"));
        var expected = confirmed ? new Reply("Complete", Confirmed: 1) :
            delivered ? new Reply("Complete", Reconciled: 1) : new Reply("Complete", Sent: 1);
        Check(recovery == expected, $"Unexpected recovery at {gate}: {recovery}.");
        Verify(session, key, original);
        Check(await Child.Call(new(session, "recover")) == new Reply("Complete", Confirmed: 1),
            "Already confirmed work was resubmitted.");
        Console.WriteLine($"PASS {gate,-19} send={recovery.Sent} reconcile={recovery.Reconciled} confirmed={recovery.Confirmed}");
    }

    private static async Task Concurrent()
    {
        var session = Guid.NewGuid();
        var key = Guid.NewGuid();
        var start = new Rendezvous(4);
        var submissions = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Child.Call(Submit(session, key, "outbox.prepared"), start)));
        Check(submissions.Count(r => r.Status == "Committed") == 1 &&
            submissions.Count(r => r.Status == "Replay") == 3, "Duplicate outbox commits.");
        Check((await Child.Call(Submit(session, key, source: "Tokyo"))).Status == "Conflict", "Key reuse accepted.");

        var pending = Inspect(session, "outbox").Read(key)!;
        var publish = new Rendezvous(4);
        var deliveries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Child.Call(new(session, "receive", pending, Pause: "receiver.prepared"), publish)));
        var receipt = deliveries.Select(d => d.Item!.Receipt).Distinct().Single();
        Check(deliveries.Count(d => d.Status == "Committed") == 1 &&
            deliveries.Count(d => d.Status == "Replay") == 3, "Duplicate receiver commits.");

        var confirm = new Rendezvous(4);
        var recoveries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Child.Call(new(session, "recover", Pause: "acks.prepared"), confirm)));
        Check(recoveries.All(r => r == new Reply("Complete", Reconciled: 1)), "Concurrent reconciliation failed.");
        Verify(session, key, receipt);
        Console.WriteLine("PASS 4 concurrent senders, receivers and reconcilers, one stable receipt");
    }

    private static async Task Conflict()
    {
        var session = Guid.NewGuid();
        var key = new Guid("00000000-0000-0000-0000-000000000001");
        var independent = new Guid("00000000-0000-0000-0000-000000000002");
        var inputs = new[] { "Tokyo", Source };
        var race = new Rendezvous(2);
        var attempts = await Task.WhenAll(inputs.Select(input => Child.Call(
            new(session, "receive", new(key, Dispatch.Plan.Pack(input)), Pause: "receiver.prepared"), race)));
        var winner = attempts.Single(r => r.Status == "Committed").Item!;
        int loser = Enumerable.Range(0, 2).Single(i => attempts[i].Status == "Conflict");
        Check((await Child.Call(Submit(session, key, source: inputs[loser]))).Status == "Committed" &&
            (await Child.Call(Submit(session, independent))).Status == "Committed", "Failed to prepare keys.");
        Check(await Child.Call(new(session, "recover")) == new Reply("Conflict", Sent: 1),
            "Conflicting key suppressed independent delivery.");
        var stored = Inspect(session, "receiver").Read(key)!;
        Check(stored.Matches(winner) && stored.Receipt == winner.Receipt, "Conflict replaced receiver state.");
        var only = Inspect(session, "acks").Records().Single();
        Check(only.Key == independent && only.Receipt == Inspect(session, "receiver").Read(independent)?.Receipt,
            "Sender acknowledged the wrong key.");
        Console.WriteLine("PASS competing downstream payloads, conflict isolated, independent key confirmed");
    }

    private static async Task DamagedRecord()
    {
        var session = Guid.NewGuid();
        var key = Guid.NewGuid();
        await Child.Call(Submit(session, key));
        var entry = Directory.EnumerateFiles(Inspect(session, "outbox").Root, "entry.json",
            SearchOption.AllDirectories).Single();
        string original = File.ReadAllText(entry);
        string changed = original.Replace(Convert.ToBase64String(Expected), Convert.ToBase64String("other"u8));
        Check(changed != original, "Damage control failed to change the payload.");
        File.WriteAllText(entry, changed);
        Check((await Child.Call(new(session, "recover"))).Status == "Invalid" &&
            !Inspect(session, "receiver").Records().Any() && !Inspect(session, "acks").Records().Any(),
            "Damaged payload was delivered or acknowledged.");
        Console.WriteLine("PASS changed bytes rejected before delivery");
    }
}
