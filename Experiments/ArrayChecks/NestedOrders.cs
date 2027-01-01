// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class NestedOrders
{
    [GiveRecord("Receipts.Branch")]
    private readonly record struct Branch(int Region, int Code);
    [GiveRecord("Receipts.Price")]
    private readonly record struct Price(int Code, int Cents);
    [GiveRecord("Receipts.Sale")]
    private readonly record struct Sale(Branch Branch, int Quantity, Price Price);
    [GiveRecord("Receipts.Volume")]
    private readonly record struct Volume(int Sales, int Items);
    [GiveRecord("Receipts.Charges")]
    private readonly record struct Charges(int Cents, int Largest);
    [GiveRecord("Receipts.Summary")]
    private readonly record struct Summary(Volume Volume, Charges Charges);
    [GiveRecord("Receipts.Sale")]
    private readonly record struct WrongSale(Price Branch, int Quantity, Price Price);

    private static Summary[] Calculate(Sale[] rows)
    {
        var result = new Summary[16];
        foreach (var row in rows)
        {
            ref var prior = ref result[row.Branch.Code];
            int amount = checked(row.Quantity * row.Price.Cents);
            prior = new(new(prior.Volume.Sales + 1, checked(prior.Volume.Items + row.Quantity)),
                new(checked(prior.Charges.Cents + amount), Math.Max(prior.Charges.Largest, amount)));
        }
        return result;
    }

    internal static void Run(TextWriter? evidence = null)
    {
        int checks = 0;
        void Check(bool value, string why)
        {
            if (!value) throw new Exception(why);
            checks++;
        }
        void Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name}.");
        }
        static SourceText Load(string stem) =>
            new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "orders", stem + ".gv")), stem + ".gv");

        var source = Load("Receipts");
        var caller = Load("Register");
        var body = GiveModule.Create("Receipts", [source]).Write();
        var pin = GiveModule.Read(body, Convert.ToHexStringLower(SHA256.HashData(body)));
        var direct = GivePackage.BindComponent<Sale[], Summary[]>("Receipts.Group", [source]);
        var editable = GivePackage.BindComponent<Sale[], Summary[]>("Register.Close", [source, caller]);
        var sealedCall = GivePackage.BindComponent<Sale[], Summary[]>("Register.Close", [caller], [pin]);
        Reject<InvalidDataException>(() =>
            GivePackage.BindComponent<WrongSale[], Summary[]>("Register.Close", [caller], [pin]));

        Sale[] sample = [new(new(40,2), 3, new(9,120)), new(new(41,1), 7, new(2,13)),
            new(new(30,2), 4, new(11,50)), new(new(41,1), -1, new(2,13))];
        Sale[] separate = [new(new(1,0), 1, new(0,int.MaxValue)), new(new(9,1), 1, new(1,int.MaxValue))];
        // Identical key and price-code values make a projection swap invisible
        // on these rows. The independent proof must still tell them apart.
        Sale[] same = [new(new(1,2), 2, new(2,34)), new(new(1,3), -4, new(3,56))];
        Sale[] many = [.. Enumerable.Range(0,4099).Select(i =>
            new Sale(new(1 + i % 4, i & 15), i % 11 - 4, new(i % 2 == 0 ? int.MaxValue : int.MinValue, i % 97)))];
        foreach (var function in new[] { direct, editable, sealedCall })
        {
            Check(function.RequiresRowBounds && function.RequiredBounds.SequenceEqual([1,2,4]),
                function.ReductionRefusal ?? "Expected three noncontiguous leaves");
            foreach (var rows in new[] { sample, separate, same, Array.Empty<Sale>(), many })
            {
                var expected = Calculate(rows);
                var actual = function.Run(rows, out var report);
                Check(report.Path == "grouped" && report.Reduction != null && actual.SequenceEqual(expected),
                    "CPU grouping of nested rows");
                var proof = report.Reduction!;
                Check(proof.Reads.SequenceEqual([1,2,4]) &&
                    proof.Input!.LeafPath(1) == "branch.code" && proof.Input.LeafPath(3) == "price.code" &&
                    proof.Input.LeafPath(4) == "price.cents" && proof.Result!.LeafPath(2) == "charges.cents",
                    "Nested field positions");
                if (rows == separate) Check(proof.MaximumRowsPerKey == 1, "Shared signed bound");
                if (rows == many)
                    Check(report.Ranges == Math.Min(2, Environment.ProcessorCount), "Multiple CPU ranges");
                if (function == direct && evidence != null && rows != many)
                    BatchBounds.WriteRows(evidence, proof, rows.Select(r => new[] { r.Branch.Region,
                        r.Branch.Code, r.Quantity, r.Price.Code, r.Price.Cents }));
                if (rows != many)
                    Check(function.RunChecked(rows).SequenceEqual(expected) &&
                        function.RunPrepared(rows).SequenceEqual(expected), "Normal evaluation");
                int runs = 0;
                int[] Device(GroupedRows p, int[] columns, int count, CancellationToken token)
                {
                    runs++;
                    Check(p.Reads.SequenceEqual([1,2,4]) && count == rows.Length &&
                        columns.SequenceEqual(rows.Select(r => r.Branch.Code).Concat(rows.Select(r => r.Quantity))
                            .Concat(rows.Select(r => r.Price.Cents))), "Unexpected staging order");
                    p.ValidateColumns(columns, count, token);
                    return [.. expected.SelectMany(r => new[] { r.Volume.Sales, r.Volume.Items,
                        r.Charges.Cents, r.Charges.Largest })];
                }
                Check(function.RunWithDevice(rows, Device, GroupedDeviceMode.Compare, out var compared)
                    .SequenceEqual(expected) && compared.Path == "compare" && runs == 1, "Wrong device result");
            }

            static int[] Forbidden(GroupedRows proof, int[] columns, int count, CancellationToken token) =>
                throw new Exception("Unexpected dispatch");
            Sale[] invalid = [.. sample, new(new(0,3), 1, new(5,1))];
            Reject<ContractException>(() => function.RunWithDevice(invalid, Forbidden, GroupedDeviceMode.Required, out _));
            Reject<ContractException>(() => function.RunChecked(invalid));
            Reject<ContractException>(() => function.RunPrepared(invalid));
            Sale[] risky = [new(new(1,0), 1, new(1,int.MaxValue)), new(new(1,0), -1, new(1,1))];
            Check(function.RunWithDevice(risky, Forbidden, GroupedDeviceMode.Automatic, out var fallback)
                .SequenceEqual(Calculate(risky)) && fallback.Path == "prepared" &&
                fallback.Reason == "possible overflow in charges.cents", "Unproved signed prefix");
            Reject<NotSupportedException>(() =>
                function.RunWithDevice(risky, Forbidden, GroupedDeviceMode.Required, out _));
            Reject<OverflowException>(() =>
                function.RunWithDevice([risky[0],risky[0]], Forbidden, GroupedDeviceMode.Automatic, out _));
            Reject<IterationLimitException>(() =>
                function.RunWithDevice(sample, Forbidden, GroupedDeviceMode.Automatic, out _, iterations: new(19)));
            Check(function.Run(sample).SequenceEqual(Calculate(sample)), "Fresh request after refusal");
        }
        if (evidence == null) Console.WriteLine($"PASS {checks} nested integer record reduction checks");
    }
}
