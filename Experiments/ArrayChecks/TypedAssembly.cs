// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A shared subassembly exercises references to previous immutable values.
// Physical zero cells in an inactive PartId must never run its validator.
internal static class TypedAssembly
{
    [GiveRecord("Parts.Bill")]
    private sealed record Bill(PublishedCase[] Parts);

    private static PublishedRecord Id(int n) =>
        new("Parts.PartId", new Dictionary<string, object> { ["number"] = n });
    private static PublishedCase Piece(int cents) =>
        new("Parts.Part", "Piece", new Dictionary<string, object> { ["cents"] = cents });
    private static PublishedCase Pair(int left, int right) =>
        new("Parts.Part", "Pair", new Dictionary<string, object> { ["left"] = Id(left), ["right"] = Id(right) });
    private static PublishedCase Pack(int item, int count) =>
        new("Parts.Part", "Pack", new Dictionary<string, object> { ["item"] = Id(item), ["copies"] = count });
    private static SourceText Source(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "assembly", name + ".gv")), name + ".gv");

    private static (ReadOnlyMemory<byte>, string) Pin(GiveModule module)
    {
        var bytes = module.Write();
        return (bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool valid, string why)
        {
            if (!valid) throw new Exception("Typed assembly: " + why);
            checks++;
        }
        void Refuse<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        var parts = Source("Parts");
        var view = Source("Assembly");
        var caller = Source("Estimate");
        var producer = GiveModule.Create("Parts", [parts]);
        var reader = GiveModule.CreateWithImports("Assembly", [view], [producer], new());
        var pins = GiveModule.ReadMany([Pin(reader), Pin(producer)], new());
        var original = new GivePackage([caller, parts, view], entries: ["Estimate.main"]);
        var mixed = new GivePackage([caller, view], modules: [producer], entries: ["Estimate.main"]);
        var sealedApp = new GivePackage([caller], modules: pins, entries: ["Estimate.main"]);
        Check(original.Model.Write().SequenceEqual(sealedApp.Model.Write()) &&
            mixed.Model.Write().SequenceEqual(sealedApp.Model.Write()), "reopened source and module shapes");
        var sample = GivePackage.BindComponent<int, Bill>("Parts.Sample", [parts]);
        var total = GivePackage.BindComponent<Bill, int>("Assembly.Total", [view], [producer]);
        var echo = GivePackage.BindComponent<Bill, Bill>("Rows.Echo", [new(
            "namespace Rows; import Parts; public Bill Echo(Bill bill){return bill;}", "Rows.gv")], [producer]);
        var price = GivePackage.BindComponent<int, int>("Estimate.main", [caller], pins);
        var part = sample.Output.Fields.Single().Type.Element!;
        Check(part.IsUnion && part.Cases[1].Fields is [("left", { Name: "Parts.PartId" }),
            ("right", { Name: "Parts.PartId" })] && part.Cases[0].Fields.Length == 1,
            "logical alternative fields with nominal references");
        foreach (bool reference in new[] { true, false })
        {
            int Value(Bill bill) => reference ? total.RunChecked(bill) : total.RunPrepared(bill);
            void Fails(ScalarFailure kind, params PublishedCase[] data) => Check(
                total.TryRun(new(data), reference) is ScalarResult<int>.Failure bad && bad.Kind == kind, kind.ToString());
            foreach (int n in new[] { 0, 1, 12, 90, 715827879 })
            {
                var bill = reference ? sample.RunChecked(n) : sample.RunPrepared(n);
                Check(bill.Parts is [{ Case: "Piece" }, { Case: "Pack" }, { Case: "Pair" },
                    { Case: "Piece" }, { Case: "Pair" }] &&
                    bill.Parts[2].Fields["right"] is PublishedRecord { Type: "Parts.PartId" } id &&
                    id.Fields["number"].Equals(2), "selected children");
                Check(Value(bill) == n*3+10 && price.TryRun(n, reference) is ScalarResult<int>.Success ok &&
                    ok.Value == n*3+10, "direct and generated " + n);
                // Two pairs and one pack require five input validations.
                Refuse<EntryCallLimitException>(() => echo.TryRun(bill, reference, callLimit: 4));
                var snapshot = ((ScalarResult<Bill>.Success)echo.TryRun(bill, reference, callLimit: 5)).Value;
                bill.Parts[0] = Piece(-10);
                Check(Value(snapshot) == n*3+10 && Value(bill) == -20, "detached publication");
            }
            Check(echo.TryRun(new([Piece(6)]), reference, callLimit: 0) is ScalarResult<Bill>.Success,
                "no validator or synthetic invocation on inactive fields");
            Check(Value(new([Piece(5), Pair(1,1), Pair(2,2)])) == 20, "shared earlier parts");
            Fails(ScalarFailure.Contract);
            Fails(ScalarFailure.Contract, Pair(1,1));
            Fails(ScalarFailure.Contract, Piece(4), Pack(3,1), Piece(7));
            Fails(ScalarFailure.Contract, Piece(1), Pack(1,0));
            Fails(ScalarFailure.Contract, Piece(1), Pair(1,0));
            Fails(ScalarFailure.Contract, Piece(1), Pack(-1,2));
            Fails(ScalarFailure.Overflow, Piece(int.MaxValue), Pair(1,1));
            Fails(ScalarFailure.Overflow, Piece(int.MinValue), Pack(1,2));
            var foreign = Pair(1,1) with { Fields = new Dictionary<string,object> {
                ["left"] = Id(1), ["right"] = Id(1) with { Type = "Other.PartId" } } };
            Refuse<InvalidDataException>(() => Value(new([Piece(5), foreign])));
            Refuse<InvalidDataException>(() => echo.TryRun(new([foreign]), reference));
            var bad = Pair(1,0);
            Check(echo.TryRun(new([bad]), reference) is ScalarResult<Bill>.Failure { Kind: ScalarFailure.Contract },
                "selected validator at a whole-value input, no user inspection");
            const int depth = 4096;
            var chain = new PublishedCase[depth];
            chain[0] = Piece(3);
            for (int i = 1; i < depth; i++) chain[i] = Pack(i,1);
            var row = new Bill(chain);
            long visits = 0;
            var result = total.TryRun(row, reference, iterations: new(depth, e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
            }));
            Check(result is ScalarResult<int>.Success { Value: 3 } && visits == depth, "deep iterative walk");
            Refuse<IterationLimitException>(() => total.TryRun(row, reference, iterations: new(depth-1)));
            chain[^1] = Pack(depth,1);
            Fails(ScalarFailure.Contract, chain);
            chain[^1] = Pack(1,5);
            Check(Value(row) == 15, "repair without rebinding");
        }
        Console.WriteLine($"PASS {checks} typed assembly, shape, demand, sharing and bounded traversal checks");
    }
}
