// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BatchBounds
{
    [GiveRecord("Sales.Line")]
    private readonly record struct Line(int Store, int Receipt, int Quantity, int Cents);
    [GiveRecord("Sales.Daily")]
    private readonly record struct Daily(int Lines, int Units, int Amount, int Largest);

    private static Daily[] Expected(Line[] sales)
    {
        var answer = new Daily[16];
        foreach (var sale in sales)
        {
            int index = sale.Store;
            int cost = checked(sale.Quantity * sale.Cents);
            var prior = answer[index];
            answer[index] = new(prior.Lines + 1, checked(prior.Units + sale.Quantity),
                checked(prior.Amount + cost), Math.Max(prior.Largest, cost));
        }
        return answer;
    }

    // Test data for the independent arithmetic checks. This is a projection
    // of the proof used for this invocation, never an input to the runtime.
    private static void Write(TextWriter writer, GroupedRows proof, Line[] data) =>
        WriteRows(writer, proof, data.Select(x => new[] { x.Store, x.Receipt, x.Quantity, x.Cents }));

    internal static void WriteRows(TextWriter writer, GroupedRows proof, IEnumerable<int[]> data)
    {
        string[] Paths(RecordLayout row) => [.. Enumerable.Range(0, row.Leaves.Length).Select(row.LeafPath)];
        writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            proof.MaximumRows, proof.MaximumRowsPerKey, proof.Groups, proof.MaximumKey,
            Key = proof.Key.Id,
            Ranges = proof.InputRanges.Select(b => new { b.Field, b.Minimum, b.Maximum }),
            Inputs = data, Columns = Paths(proof.Input!), Results = Paths(proof.Result!),
            Terms = proof.Expressions.Select(t => new { t.Id, t.Op, t.Number, Args = t.Args.Select(a => a.Id) }),
            Fields = proof.Fields.Select(f => new
            {
                f.Operation, Value = f.Value.Id, f.Minimum, f.Maximum, f.ContributionMinimum, f.ContributionMaximum
            })
        }));
    }

    internal static void Run(TextWriter? evidence = null)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "orders", "Sales.gv"));
        var sales = new SourceText(text, "Sales.gv");
        var caller = new SourceText("""
            namespace Office;
            import Sales;
            public Daily[] Report(Line[] rows) { return Close(rows); }
            """, "Office.gv");
        var blob = GiveModule.Create("Sales", [sales]).Write();
        var pin = GiveModule.Read(blob, Convert.ToHexStringLower(SHA256.HashData(blob)));
        var direct = GivePackage.BindComponent<Line[], Daily[]>("Sales.Close", [sales]);
        var source = GivePackage.BindComponent<Line[], Daily[]>("Office.Report", [sales, caller]);
        var pinned = GivePackage.BindComponent<Line[], Daily[]>("Office.Report", [caller], [pin]);
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }
        void Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name}.");
        }

        Line[] ordinary = [new(1, 3701, 2, 1495), new(1, 3702, 3, 2190), new(8, 3703, 1, 460)];
        Line[] refunded = [.. ordinary, new(1, -3701, -2, 1495)];
        Line[] spread = [new(1, 0, 1, int.MaxValue), new(2, 0, 1, int.MaxValue)];
        Line[] credits = [new(1, 0, int.MinValue, 1), new(2, 0, int.MinValue, 1)];
        Line[] signed = [new(0, 0, 9, -3), new(0, 1, -5, -7), new(1, 2, -1, 3)];
        Line[] cancelHigh = [new(0, 0, int.MaxValue, 1), new(0, 1, -1, 1), new(0, 2, 1, 1)];
        Line[] cancelLow = [new(0, 0, int.MinValue, 1), new(0, 1, 1, 1), new(0, 2, -1, 1)];
        Line[] crossed = [new(0, 0, int.MaxValue, 0), new(0, 0, 0, int.MaxValue)];
        Line[] equal = [new(15, int.MinValue, 1, int.MaxValue)];
        foreach (var program in new[] { direct, source, pinned })
        {
            Check(program.Reduction == null && program.RequiresRowBounds &&
                program.RequiredBounds.SequenceEqual([0, 2, 3]), "Expected a conditional, sparse proof");
            foreach (var (data, eligible) in new[] { (ordinary, true), (refunded, true),
                (credits, true), (signed, true), (cancelHigh, false), (cancelLow, false),
                (spread, true), (crossed, false), (equal, true), (Array.Empty<Line>(), true), (ordinary, true) })
            {
                var expected = Expected(data);
                var cpu = program.Run(data, out var route);
                Check(cpu.SequenceEqual(expected) && program.RunPrepared(data).SequenceEqual(expected) &&
                    program.RunChecked(data).SequenceEqual(expected), "Reference differs");
                Check(route.Path == (eligible ? "grouped" : "prepared") &&
                    (route.Reason == null) == eligible && (route.Reduction != null) == eligible, "Guard decision");
                if (evidence != null && program == direct && route.Reduction is { } admittedProof)
                    Write(evidence, admittedProof, data);
                int dispatched = 0;
                int[] Device(GroupedRows proof, int[] columns, int count, CancellationToken token)
                {
                    dispatched++;
                    Check(proof.MaximumRows == count && proof.Reads.SequenceEqual([0, 2, 3]) &&
                        proof.InputBounds.Select(x => x.Field).Order().SequenceEqual([0, 2, 3]) &&
                        proof.Input!.Port.EndsWith("@unit.Sales", StringComparison.Ordinal) &&
                        proof.Result!.Port.EndsWith("@unit.Sales", StringComparison.Ordinal), "Lost nominal identity");
                    Check(columns.SequenceEqual(data.Select(x => x.Store).Concat(data.Select(x => x.Quantity))
                        .Concat(data.Select(x => x.Cents))), "Receipt was dispatched or fields were renumbered");
                    proof.ValidateColumns(columns, count, token);
                    Reject<InvalidDataException>(() => proof.ValidateColumns(new int[3 * (count + 1)], count + 1));
                    Reject<InvalidDataException>(() => proof.ValidateColumns([0], count));
                    if (count > 0)
                    {
                        var changed = (int[])columns.Clone();
                        changed[0] = 16;
                        Reject<InvalidDataException>(() => proof.ValidateColumns(changed, count));
                        changed[0] = -1;
                        Reject<InvalidDataException>(() => proof.ValidateColumns(changed, count));
                    }
                    if (data == refunded)
                    {
                        Check(proof.InputRanges.Contains((2, -2, 3)) && proof.Fields[2].ContributionMinimum == -4380,
                            "Lost a negative endpoint");
                        var changed = (int[])columns.Clone();
                        changed[count] = -3;
                        Reject<InvalidDataException>(() => proof.ValidateColumns(changed, count));
                        var staged = expected.SelectMany(row => new[] { row.Lines, row.Units, row.Amount, row.Largest }).ToArray();
                        staged[3] = -1;
                        Reject<InvalidDataException>(() => proof.ValidateResult(staged, count));
                        staged[3] = 0;
                        staged[2] = proof.Fields[2].Minimum - 1;
                        Reject<InvalidDataException>(() => proof.ValidateResult(staged, count));
                    }
                    if (data == spread || data == credits)
                    {
                        Check(proof.MaximumRowsPerKey == 1, "Largest two lines need separate stores");
                        var replacement = (int[])columns.Clone();
                        (replacement[0], replacement[1]) = (replacement[1], replacement[0]);
                        proof.ValidateColumns(replacement, count);
                        replacement[1] = replacement[0];
                        Reject<InvalidDataException>(() => proof.ValidateColumns(replacement, count));
                        Reject<OperationCanceledException>(() => proof.ValidateColumns(columns, count, new(true)));
                    }
                    return expected.SelectMany(x => new[] { x.Lines, x.Units, x.Amount, x.Largest }).ToArray();
                }
                var answer = program.RunWithDevice(data, Device, GroupedDeviceMode.Automatic, out var run);
                Check(dispatched == (eligible ? 1 : 0) && answer.SequenceEqual(expected) &&
                    run.Path == (eligible ? "device" : "prepared"), "Incorrect dispatch");
                if (!eligible)
                {
                    Reject<NotSupportedException>(() => program.RunWithDevice(data, Device, GroupedDeviceMode.Required, out _));
                    Check(dispatched == 0, "No dispatch on a failed guard");
                }
            }

            // ReplaceAt checks every demanded position in the shape.
            // The price column remains lazy until the result needs it.
            // Check the projection independently below.
            var overflow = new Line(2, 42, int.MaxValue, 2);
            var bounds = new Line(16, 42, 1, 1);
            int[] Forbidden(GroupedRows _, int[] __, int ___, CancellationToken ____) =>
                throw new Exception("Scheduled a failing input");
            foreach (var (data, expected) in new[] {
                (new[] { overflow }, ScalarFailure.Overflow),
                (new[] { new Line(0, 0, int.MinValue, -1) }, ScalarFailure.Overflow),
                (new[] { cancelHigh[0], cancelHigh[2], cancelHigh[1] }, ScalarFailure.Overflow),
                (new[] { cancelLow[0], cancelLow[2], cancelLow[1] }, ScalarFailure.Overflow),
                (new[] { overflow, bounds }, ScalarFailure.Bounds),
                (new[] { bounds, overflow }, ScalarFailure.Bounds),
                (new[] { equal[0], equal[0] }, ScalarFailure.Overflow) })
            {
                foreach (Func<Daily[]> invoke in new Func<Daily[]>[] {
                    () => program.Run(data), () => program.RunPrepared(data), () => program.RunChecked(data),
                    () => program.RunWithDevice(data, Forbidden, GroupedDeviceMode.Automatic, out _) })
                {
                    try { invoke(); }
                    catch (Exception e) when (ScalarRunner.Classify(e) == expected) { checks++; continue; }
                    throw new Exception("Unexpected successful total");
                }
            }
            Check(program.Run(ordinary, out var after)[1].Amount == 9560 && after.Path == "grouped",
                "Failed invocation changed the next decision");
        }

        // Keep an executable witness for the dependency above. A caller
        // asking only for the shape or number of lines skips the product.
        var bad = new Line(2, 42, int.MaxValue, 2);
        var outside = new Line(16, 42, 1, 1);
        foreach (var (result, value) in new[] {
            ("Count(days)", 16), ("days[2].lines", 1), ("days[2].units", int.MaxValue),
            ("days[2].amount", -1), ("days[2].largest", -1) })
        {
            var projection = new SourceText($$"""
                namespace Probe;
                import Sales;
                public int View(Line[] rows) { var days = Close(rows); return {{result}}; }
                """, "View.gv");
            var view = GivePackage.BindComponent<Line[], int>("Probe.View", [projection], [pin]);
            if (value == -1)
            {
                Reject<OverflowException>(() => view.Run([bad]));
                Reject<OverflowException>(() => view.RunChecked([bad]));
            }
            else Check(view.Run([bad]) == value && view.RunChecked([bad]) == value, "Unselected price");
            Reject<ArgumentOutOfRangeException>(() => view.RunChecked([bad, outside]));
            Reject<ArgumentOutOfRangeException>(() => view.Run([outside, bad]));
        }

        // Sum of all the receipts is far beyond int.MaxValue. Each
        // individual store gets 32 rows, spread through both partitions.
        // Check actual masked destinations even on rows outside any sample.
        var masked = GivePackage.BindComponent<Line[], Daily[]>("Sales.Close",
            [new(text.Replace("sale.store", "(sale.store & 15)"), "Sales.gv")]);
        var invoices = Enumerable.Range(0, 512)
            .Select(i => new Line(i - 1024, -i, 1, int.MaxValue / 32)).ToArray();
        var expectedDaily = Expected(invoices.Select(row => row with { Store = row.Store & 15 }).ToArray());
        var admitted = masked.Run(invoices, out var admittedRun);
        Check(admitted.SequenceEqual(expectedDaily) && masked.RunChecked(invoices).SequenceEqual(admitted) &&
            masked.RunPrepared(invoices).SequenceEqual(admitted), "Masked destination count");
        var qualified = admittedRun.Reduction!;
        Check(admittedRun.Path == "grouped" && qualified.MaximumRowsPerKey == 32 &&
            qualified.InputBounds.All(b => b.Field != 0), "Signed key needs only its mask");
        var staged = invoices.Select(row => row.Store).Concat(invoices.Select(row => row.Quantity))
            .Concat(invoices.Select(row => row.Cents)).ToArray();
        qualified.ValidateColumns(staged, invoices.Length);
        var completed = admitted.SelectMany(d => new[] { d.Lines, d.Units, d.Amount, d.Largest }).ToArray();
        qualified.ValidateResult(completed, invoices.Length);
        completed[0]++;
        completed[4]--;
        Reject<InvalidDataException>(() => qualified.ValidateResult(completed, invoices.Length));
        int probe = 173;
        var saved = invoices[probe];
        staged[probe] += 16;
        qualified.ValidateColumns(staged, invoices.Length);
        staged[probe]++;
        Reject<InvalidDataException>(() => qualified.ValidateColumns(staged, invoices.Length));
        invoices[probe] = saved with { Store = staged[probe] };
        Reject<OverflowException>(() => masked.RunWithDevice(invoices,
            (_, _, _, _) => throw new Exception("Overflowing group reached a device"), GroupedDeviceMode.Automatic, out _));
        Reject<OverflowException>(() => masked.RunChecked(invoices));
        invoices[probe] = invoices[probe] with { Cents = 0 };
        var conservative = masked.Run(invoices, out var deniedRun);
        Check(deniedRun.Path == "prepared" && conservative.SequenceEqual(masked.RunChecked(invoices)),
            "A safe input without a proof must use the ordered implementation");
        invoices[probe] = saved;
        Check(masked.Run(invoices, out var again).SequenceEqual(admitted) && again.Path == "grouped",
            "A refusal cannot change later admission");

        // Deliberate mixed upper bounds on the same immutable binding.
        Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            var rows = i % 2 == 0 ? refunded : cancelLow;
            var response = pinned.Run(rows, out var route, 1);
            if (route.Path != (i % 2 == 0 ? "grouped" : "prepared") || !response.SequenceEqual(Expected(rows)))
                throw new Exception("Crossed batch metadata");
        });

        // Every input accepted by a private range proof must also be
        // accepted by the original Give validator in declaration order.
        var validated = text.Replace("int cents;", "int cents; requires Receipt;")
            .Replace("public record Daily", """
                private bool Receipt(int store, int receipt, int quantity, int cents) { return receipt > 0; }
                public record Daily
                """);
        var limited = GivePackage.BindComponent<Line[], Daily[]>("Sales.Close", [new(validated, "Sales.gv")]);
        Check(limited.Run(ordinary).SequenceEqual(Expected(ordinary)), "Validated inputs");
        Reject<ContractException>(() => limited.RunWithDevice([.. ordinary, new(9, 0, 1, 1)],
            (_, _, _, _) => throw new Exception("Invalid input reached a device"), GroupedDeviceMode.Automatic, out _));
        Reject<ContractException>(() => limited.RunChecked([.. ordinary, new(9, 0, 1, 1)]));
        if (evidence != null) Write(evidence, qualified, invoices);
        foreach (var cost in new[] { "(line.quantity * line.cents) / 3 + line.quantity % 5",
                                     "((line.quantity & 31) ^ (line.cents & 15)) | 4" })
        {
            var alternative = text.Replace("cost > day.largest", "cost < day.largest")
                .Replace("line.quantity * line.cents;", cost + ";");
            var minimum = GivePackage.BindComponent<Line[], Daily[]>("Sales.Close",
                [new(alternative, "Sales.gv")]);
            var prices = minimum.Run(signed, out var route);
            Check(prices.SequenceEqual(minimum.RunChecked(signed)) &&
                prices.SequenceEqual(minimum.RunPrepared(signed)) && route.Reduction != null, "Signed price floor");
            if (evidence != null) Write(evidence, route.Reduction!, signed);
        }
        if (evidence == null) Console.WriteLine($"PASS {checks} dynamic grouped bounds checks");
    }
}
