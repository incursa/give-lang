// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Runtime.Intrinsics;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TypedOrders
{
    [GiveRecord("Orders.Order")]
    private readonly record struct Order(int Store, int Units, int Price);
    [GiveRecord("Orders.Totals")]
    private readonly record struct Totals(int Orders, int Items, int Revenue, int Peak);
    private static SourceText Load(string file) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "orders", file + ".gv")), file + ".gv");

    private static Totals[] Expected(Order[] rows)
    {
        var answer = new Totals[1024];
        foreach (var row in rows)
        {
            int k = row.Store & 1023, count = row.Units & 31, price = row.Price & 255;
            var prior = answer[k];
            answer[k] = new(prior.Orders + 1, prior.Items + count,
                prior.Revenue + count * price, Math.Max(prior.Peak, count * price));
        }
        return answer;
    }

    internal static void Run()
    {
        int checks = 0;
        void Check(bool result, string reason)
        {
            if (!result) throw new Exception(reason);
            checks++;
        }
        var orders = Load("Orders");
        var counter = Load("Counter");
        var blob = GiveModule.Create("Orders", [orders]).Write();
        var pin = GiveModule.Read(blob, Convert.ToHexStringLower(SHA256.HashData(blob)));
        var direct = GivePackage.BindComponent<Order[], Totals[]>("Orders.Group", [orders]);
        var source = GivePackage.BindComponent<Order[], Totals[]>("Counter.Stores", [counter, orders]);
        var pinned = GivePackage.BindComponent<Order[], Totals[]>("Counter.Stores", [counter], [pin]);
        var inline = Variant("groups = ReplaceAt(groups, key, Include(groups[key], order));", """
            var prior = groups[key];
            var units = order.units & 31;
            var cost = units * (order.price & 255);
            var largest = if (cost > prior.peak) { cost } else { prior.peak };
            groups = ReplaceAt(groups, key, Totals(prior.orders + 1, prior.items + units, prior.revenue + cost, largest));
            """);
        GiveComponent<Order[], Totals[]> Variant(string original, string replacement)
        {
            if (!orders.Text.Contains(original)) throw new Exception("Missing variant");
            return GivePackage.BindComponent<Order[], Totals[]>("Orders.Group",
                [new(orders.Text.Replace(original, replacement), "Orders.gv")]);
        }

        Order[] rows = [new(1, 2, 5), new(1, 3, 6), new(2, 1, 7)];
        foreach (var program in new[] { direct, source, pinned, inline })
        {
            var proof = program.Reduction ?? throw new Exception(program.Name + ": " + program.ReductionRefusal);
            Check(proof.Input?.Name == "Order" && proof.Result?.Name == "Totals" &&
                proof.Groups == 1024 && proof.MaximumKey == 1023 &&
                proof.MaximumRows == ColumnOperation.Capacity("int") &&
                proof.Fields.Select(f => f.Operation).SequenceEqual(["sum", "sum", "sum", "max"]) &&
                proof.Fields[2].Maximum == 31 * 255 * proof.MaximumRows &&
                ReferenceEquals(proof.Fields[2].Value, proof.Fields[3].Value), "Trusted shared expression");
            var output = program.RunChecked(rows);
            Check(output[1] == new Totals(2, 5, 28, 18) && output[2] == new Totals(1, 1, 7, 7) &&
                output.SequenceEqual(program.RunPrepared(rows)) && output.SequenceEqual(program.Run(rows, out var route)) &&
                route.Path == "grouped" && route.VectorBlocks == (Vector128.IsHardwareAccelerated ? 1 : 0) &&
                proof.Reads.SequenceEqual([0, 1, 2]), "Typed order totals");
        }
        var cross = Variant("prior.revenue + cost", "prior.items + cost");
        Check(cross.Reduction == null && cross.Run(rows, out var fallback)[1].Revenue == 20 &&
            fallback.Path == "prepared", "Cross-field recurrence");
        foreach (var refused in new[] {
            Variant("groups[key]", "groups[0]"),
            Variant("order.store & 1023", "order.store & 2047"),
            Variant("prior.items + units", "prior.items + prior.orders"),
            Variant("Totals(0, 0, 0, 0)", "Totals(1, 0, 0, 0)"),
            Variant("public Totals[] Group", "public serial Totals[] Group"),
            Variant("var key = order.store", "if (order.units == 0) { break; } var key = order.store"),
            Variant("order.price & 255", "order.price / order.units") })
        {
            Check(refused.Reduction == null &&
                refused.Run(rows, out var route).SequenceEqual(refused.RunChecked(rows)) &&
                route.Path == "prepared", "Unsafe merge or altered evaluation order");
        }
        // Only an explicit outage may replay this pure work. The device
        // receives a private copy, including on a fallback or cancellation.
        int attempts = 0;
        var expectedCells = Expected(rows).SelectMany(x => new[] { x.Orders, x.Items, x.Revenue, x.Peak }).ToArray();
        int[] Staged(GroupedRows proof, int[] data, int count, CancellationToken token)
        {
            attempts++;
            Check(proof.Reads.SequenceEqual([0, 1, 2]) && count == rows.Length &&
                data.SequenceEqual(rows.Select(x => x.Store).Concat(rows.Select(x => x.Units)).Concat(rows.Select(x => x.Price))),
                "Staged columns differ");
            Array.Fill(data, -1);
            return expectedCells;
        }
        int[] Offline(GroupedRows proof, int[] data, int count, CancellationToken token)
        {
            Staged(proof, data, count, token);
            throw new GroupedDeviceUnavailableException("unavailable after draining");
        }
        void Refuse<T>(Action invoke, int expectedAttempts) where T : Exception
        {
            attempts = 0;
            try { invoke(); }
            catch (T) { Check(attempts == expectedAttempts, "Wrong device attempt count"); return; }
            throw new Exception($"Expected {typeof(T).Name}.");
        }
        var deviceTotals = direct.RunWithDevice(rows, Staged, GroupedDeviceMode.Compare, out var matched);
        Check(attempts == 1 && deviceTotals.SequenceEqual(Expected(rows)) && matched.Path == "compare", "Verified device");
        var rescue = direct.RunWithDevice(rows, Offline, GroupedDeviceMode.Automatic, out var rescued);
        Check(attempts == 2 && rescue.SequenceEqual(deviceTotals) && rescued.Path == "cpu-fallback", "CPU recovery");
        Refuse<GroupedDeviceUnavailableException>(() =>
            direct.RunWithDevice(rows, Offline, GroupedDeviceMode.Required, out _), 1);
        Refuse<GroupedDeviceUnavailableException>(() =>
            direct.RunWithDevice(rows, Offline, GroupedDeviceMode.Compare, out _), 1);
        Refuse<NotSupportedException>(() =>
            direct.RunWithDevice(rows, Staged, GroupedDeviceMode.Required, out _, callLimit: 12), 0);
        Refuse<NotSupportedException>(() =>
            cross.RunWithDevice(rows, Staged, GroupedDeviceMode.Compare, out _), 0);
        Check(cross.RunWithDevice(rows, Offline, GroupedDeviceMode.Automatic, out var skip)[1].Revenue == 20 &&
            attempts == 0 && skip.Path == "prepared", "No dispatch for dependency");
        Refuse<IterationLimitException>(() =>
            direct.RunWithDevice(rows, Staged, GroupedDeviceMode.Automatic, out _, iterations: new(1026)), 0);
        foreach (int[] invalid in new[] { Array.Empty<int>(), new int[expectedCells.Length],
            expectedCells.Select((x, i) => i == 4 ? -1 : x).ToArray(),
            expectedCells.Select((x, i) => i == 5 ? int.MaxValue : x).ToArray() })
            Refuse<InvalidDataException>(() => direct.RunWithDevice(rows, (_, _, _, _) =>
                { attempts++; return invalid; }, GroupedDeviceMode.Automatic, out _), 1);
        // Plausible bounds, incorrect total. A compare must still refuse.
        Refuse<InvalidDataException>(() => direct.RunWithDevice(rows, (_, _, _, _) =>
        {
            attempts++;
            var wrong = (int[])expectedCells.Clone();
            wrong[6]--;
            return wrong;
        }, GroupedDeviceMode.Compare, out _), 1);
        Refuse<IOException>(() => direct.RunWithDevice(rows, (_, _, _, _) =>
            { attempts++; throw new IOException(); }, GroupedDeviceMode.Automatic, out _), 1);
        foreach (bool outage in new[] { false, true })
        {
            using var canceled = new CancellationTokenSource();
            attempts = 0;
            try
            {
                direct.RunWithDevice(rows, (_, _, _, token) =>
                {
                    attempts++;
                    Check(token == canceled.Token, "Device cancellation token");
                    canceled.Cancel();
                    if (outage) throw new GroupedDeviceUnavailableException("while canceling");
                    return expectedCells;
                }, GroupedDeviceMode.Automatic, out _, token: canceled.Token);
                throw new Exception("Canceled dispatch published");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == canceled.Token)
            { Check(attempts == 1, "Canceled dispatch retried"); }
        }
        var random = new Random(9873);
        int peak = 0;
        foreach (int size in new[] { 0, 1, 2, 31, 32, 33, 255, 256, 257, 2048, 4097, 65537, ColumnOperation.Capacity("int") })
        {
            var data = Enumerable.Range(0, size).Select(i => new Order(
                i % 7 == 0 ? -1 : random.Next(-3917, 4892), random.Next(-65, 80), random.Next(-719, 876))).ToArray();
            if (size == ColumnOperation.Capacity("int")) Array.Fill(data, new(-1, -1, -1));
            var expected = Expected(data);
            var actual = source.Run(data, out var run, 4);
            Check(expected.SequenceEqual(actual) && run.Ranges <= Math.Min(4, Environment.ProcessorCount) &&
                run.PeakWorkers <= run.Ranges && (run.PeakWorkers > 0) == (size > 0), "Independent grouped output");
            peak = Math.Max(peak, run.PeakWorkers);
            if (size <= 257)
                Check(expected.SequenceEqual(source.RunChecked(data)) && expected.SequenceEqual(source.RunPrepared(data)) &&
                    expected.SequenceEqual(inline.Run(data)), "Checked, prepared, helper and inline parity");
            Check(expected.SequenceEqual(pinned.Run(data, out var single, 1)) && single.PeakWorkers <= 1, "Bounded workers");
        }
        Console.WriteLine($"Typed order peak {peak}, Vector128 {Vector128.IsHardwareAccelerated}");
        int visits = 0;
        Check(direct.Run(rows, out var observed, iterations: new(1027, e =>
            { if (e.Phase == IterationPhase.Visit) visits++; })).SequenceEqual(Expected(rows)) &&
            visits == 1027 && observed.Path == "prepared", "Observed plan must actually execute");
        try
        {
            direct.Run(rows, iterations: new(1026));
            throw new Exception("Iteration quota bypass");
        }
        catch (IterationLimitException) { checks++; }
        try
        {
            direct.Run(rows, callLimit: 0);
            throw new Exception("Dispatch quota bypass");
        }
        catch (EntryCallLimitException) { checks++; }
        try
        {
            direct.Run(new Order[ColumnOperation.Capacity("int") + 1]);
            throw new Exception("Excess capacity accepted");
        }
        catch (InvalidDataException) { checks++; }
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try
        {
            direct.Run(rows, stop.Token);
            throw new Exception("Cancellation bypass");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { checks++; }
        Console.WriteLine($"PASS {checks} typed order checks");
    }
}
