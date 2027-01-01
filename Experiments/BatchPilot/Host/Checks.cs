// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace BatchPilot;

internal static class Checks
{
    private const string Header = "order_id,customer,sku,quantity,zone\n";
    private static MemoryStream Csv(string rows) => new(Encoding.UTF8.GetBytes(Header + rows));
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool ok, string test)
    {
        if (!ok) throw new InvalidOperationException($"Failed check: {test}");
    }

    private static async Task Throws<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    internal static async Task Run()
    {
        foreach (int jobs in new[] { 1, 4 })
        {
            using var valid = File.OpenRead(Program.Fixture("orders.csv"));
            Require((await Market.Batch.RunAsync(valid, jobs)).SequenceEqual([
                new OrderResult(2, "G100", 1399, null), new(3, "G101", 5130, null),
                new(4, "G102", 3897, null), new(5, "G103", 4049, null)]), "valid orders");
            using var mixed = File.OpenRead(Program.Fixture("mixed.csv"));
            Require((await Market.Batch.RunAsync(mixed, jobs)).SequenceEqual([
                new OrderResult(2, "G201", 5196, null), new(3, "G202", null, "invalid_quantity"),
                new(4, "G203", null, "unknown_sku"), new(5, "G204", null, "insufficient_stock"),
                new(6, "G201", null, "duplicate_id"), new(7, "G205", null, "invalid_zone"),
                new(8, null, null, "invalid_csv"), new(9, "G207", 3464, null)]), "row isolation");
        }
        await IntakeChecks();
        await Pricing();
        await Concurrency();
        await Cancellation();
        Console.Error.WriteLine("PASS grocery fixtures, CSV bounds, provider validation, pricing, concurrency and cancellation");
    }

    private static async Task IntakeChecks()
    {
        int calls = 0;
        var batch = new OrderBatch((sku, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<string[]>([sku, "1"]);
        }, Market.Delivery);
        await Throws<InvalidDataException>(batch.RunAsync(new MemoryStream([0xff])));
        await Throws<InvalidDataException>(batch.RunAsync(new MemoryStream(new byte[Intake.MaxBytes + 1])));
        await Throws<InvalidDataException>(batch.RunAsync(new MemoryStream("wrong\n"u8.ToArray())));
        await Throws<InvalidDataException>(batch.RunAsync(Csv("A,X,OATS,1,local\n" + string.Concat(Enumerable.Repeat("x\n", Intake.MaxRows)))));
        await Throws<ArgumentOutOfRangeException>(batch.RunAsync(Csv(""), 0));
        await Throws<ArgumentOutOfRangeException>(batch.RunAsync(Csv(""), 33));
        var rows = await batch.RunAsync(Csv("!,X,OATS,1,local\nA,,OATS,1,local\nA,X,OATS,1,local\n" +
            "B,X,oats,1,local\nC,X,OATS,02,local\nD,X,OATS,1000,local\n" + new string('x', 4097)));
        Require(calls == 0 && rows.Select(r => r.Error).SequenceEqual([
            "invalid_id", "invalid_customer", "duplicate_id", "invalid_sku",
            "invalid_quantity", "invalid_quantity", "invalid_csv"]), "validate before admission");
        using var bom = new MemoryStream(Encoding.UTF8.GetBytes("\uFEFF" + Header + "\r\nA,Å,OATS,1,pickup\r\n"));
        Require((await batch.RunAsync(bom)) is [{ Line: 3, TotalCents: 1 }] && bom.CanRead, "BOM and empty lines");
    }

    private static async Task Pricing()
    {
        var fees = new System.Collections.Concurrent.ConcurrentBag<(string, int)>();
        var batch = new OrderBatch((sku, _, _) => Task.FromResult<string[]>(sku switch
        {
            "LOW" => [sku, "4999"], "FREE" => [sku, "5000"], "CASE" => [sku, "101"],
            "MAX" => [sku, "100000"], "BAD" => ["OTHER", "1"], "HIGH" => [sku, "100001"],
            "SHORT" => [sku], "ZERO" => [sku, "01"], "FAULT" => throw new IOException("private"),
            "CANCEL" => throw new OperationCanceledException(), "NULL" => [sku, null!],
            _ => [sku, "1"]
        }), (zone, subtotal, _) =>
        {
            fees.Add((zone, subtotal));
            return Task.FromResult(zone == "rural" ? -1 : 5);
        });
        var results = await batch.RunAsync(Csv("""
            A,X,LOW,1,local
            B,X,FREE,1,local
            C,X,CASE,12,local
            D,X,MAX,999,local
            E,X,BAD,1,local
            F,X,HIGH,1,local
            G,X,SHORT,1,local
            H,X,ZERO,1,local
            I,X,FAULT,1,local
            J,X,FEE,1,rural
            K,X,CANCEL,1,local
            L,X,NULL,1,local
            """));
        Require(results.Take(4).Select(r => r.TotalCents).SequenceEqual([5004, 5000, 1157, 94_905_000]), "price bounds");
        Require(results.Skip(4).Select(r => r.Error).SequenceEqual(["invalid_quote", "invalid_quote",
            "invalid_quote", "invalid_quote", "provider_error", "invalid_delivery",
            "provider_error", "invalid_quote"]), "bad providers");
        Require(fees.OrderBy(pair => pair.Item2).SequenceEqual([("rural", 1), ("local", 1152), ("local", 4999)]),
            "delivery only below 5000 after discount");
    }

    private const string Three = "A,X,OATS,1,pickup\nB,X,OATS,2,pickup\nC,X,OATS,3,pickup";

    private static async Task Concurrency()
    {
        var first = Gate();
        var second = Gate();
        var third = Gate();
        var releaseFirst = Gate();
        var releaseSecond = Gate();
        var batch = new OrderBatch(async (sku, units, token) =>
        {
            var entered = units switch { 1 => first, 2 => second, _ => third };
            entered.SetResult();
            if (units == 1) await releaseFirst.Task.WaitAsync(token);
            if (units == 2) await releaseSecond.Task.WaitAsync(token);
            return [sku, "100"];
        }, Market.Delivery);
        var running = batch.RunAsync(Csv(Three), 2);
        await Task.WhenAll(first.Task, second.Task);
        Require(!third.Task.IsCompleted, "worker cap");
        releaseSecond.SetResult();
        await third.Task;
        Require(!running.IsCompleted, "pending first row");
        releaseFirst.SetResult();
        Require((await running).Select(r => r.TotalCents).SequenceEqual([100, 200, 300]), "file order");
    }

    private static async Task Cancellation()
    {
        using var stop = new CancellationTokenSource();
        var entered = Gate();
        var cleanup = Gate();
        var release = Gate();
        int calls = 0;
        var batch = new OrderBatch(async (sku, _, token) =>
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cleanup.SetResult(); await release.Task; }
            return [sku, "1"];
        }, Market.Delivery);
        var running = batch.RunAsync(Csv(Three), 1, stop.Token);
        await entered.Task;
        stop.Cancel();
        await cleanup.Task;
        Require(!running.IsCompleted, "await provider cleanup");
        release.SetResult();
        await Throws<OperationCanceledException>(running);
        await Throws<OperationCanceledException>(batch.RunAsync(Csv(Three), 1, stop.Token));
        Require(calls == 1, "no admission after cancellation");
    }
}
