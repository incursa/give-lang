// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal static class SourceChecks
{
    // Two spellings of a producer can produce one canonical blob. Repeating
    // the same declaration tuple also shares its checked enumeration.
    private const string Aliases = """
        namespace Budget;
        private const FrozenArray First = FreezeArray(3, N);
        private const FrozenArray Alias = FreezeArray(1 + 2, (N));
        private const FrozenArray Last = FreezeArray(3, Other);
        private int N(int i) { return i + 1; }
        private int Other(int i) { return 1 + i; }
        public int main(int n) { return First[n] + Alias[^1] + Last[n]; }
        """;

    private const string Huge = """
        namespace Demo;
        private record Quad { int a; int b; int c; int d; }
        private const FrozenArray Huge = FreezeArray(1048576, Item);
        private const FrozenArray Tiny = FreezeArray(1, Next);
        private Quad Item(int i) { return Quad(i,i,i,i); }
        private int Next(int i) { return i; }
        public int main(int n) { return Tiny[n]; }
        """;

    public static int Run()
    {
        int count = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidDataException(why);
            count++;
        }

        static SyntaxTree Parse(string text) => SyntaxTree.ParseGiveText(new(text, "Costs.gv"));
        static string Issues(GiveCollectionResult r) => string.Join(" | ", r.Diagnostics.Select(x => x.Code + " " + x.Message));

        void Reject(string source, string message, long visits, FrozenCollectionLimits? windows = null,
            FrozenTableLimits? table = null, string? blame = null)
        {
            var tree = Parse(source);
            using var output = new MemoryStream();
            var r = DataCompiler.FreezeCollections(tree, output, new(Iterations:visits), table, windows);
            Check(r.Query == null && r.Index == null && r.Binding.Constants.Count == 0 && output.Length == 0,
                "A rejected build published an artifact");
            Check(r.Diagnostics.Length == 1 && r.Diagnostics[0].Code == "GV2080" &&
                r.Diagnostics[0].Message.Contains(message, StringComparison.Ordinal), message + " in " + Issues(r));
            if (blame != null)
            {
                var site = tree.Root.Functions.Single(x => x.Name.Text == blame);
                Check(r.Diagnostics[0].Span == site.ReturnExpression!.Span, "Wrong declaration for " + Issues(r));
            }
            var dry = DataCompiler.FreezeCollections(tree, Stream.Null, new(Iterations:visits), table, windows);
            Check(dry.Diagnostics.SequenceEqual(r.Diagnostics), "Check and materialization diverged");
        }

        var exact = new FrozenCollectionLimits(3, 56) { TotalCount = 3, TotalBytes = 56 };
        var limits = new FrozenTableLimits(Blobs:1, Bindings:3, BlobBytes:56, StoredBytes:56, ReferencedBytes:168, BuildBytes:112);
        var tree = Parse(Aliases);
        Check(DataCompiler.IsCollectionSource(tree) && !DataCompiler.IsFrozenSource(tree), "Wrong source profile");
        using var stream = new MemoryStream();
        var accepted = DataCompiler.FreezeCollections(tree, stream, new(Iterations:6), limits, exact);
        if (accepted is not { Index: { } index, Query: { } query } || !accepted.Diagnostics.IsEmpty)
            throw new InvalidDataException(Issues(accepted));
        Check(index.BlobCount == 1 && index.BindingCount == 3 && index.StoredBytes == 56 &&
            index.ReferencedBytes == 168 && query.References.Distinct().Count() == 1, "Wrong sharing");
        Check(accepted.Binding.Constants.Count == 3 &&
            accepted.Binding.Constants.Values.All(c => c.Number == null && c.ItemCount == 3), "Exposed an internal count");
        Check(query.Entry == "Budget.main" && !query.Package.Definitions.Any(d => d.Name is "Budget.N" or "Budget.Other"),
            "Producer escaped into reader");
        var inspected = DataCompiler.FreezeCollections(tree, Stream.Null, new(Iterations:6), limits, exact);
        Check(inspected.Query?.Pin == query.Pin && inspected.Index?.Pin == index.Pin, "Inspection changed a digest");

        stream.Position = 0;
        var table = FrozenTable.Load(stream, index.Pin, limits);
        var read = FrozenQuery.Read(query.Write(), table.Index);
        var runner = new FrozenQueryRunner(read, table, query.Pin, exact, default);
        for (int n = 0; n < 3; n++)
            Check(runner.Run([n]).Equals(5 + 2 * n) && runner.RunChecked([n]).Equals(5 + 2 * n), "Invalid alias read");

        // The minimum of Huge is known before the first item. Tiny comes
        // later but cannot become the source of this failure.
        Reject(Huge, "16777260", 0, blame:"Huge");
        Reject(Aliases, "Last", 5, blame:"Last");
        Reject(Aliases, "TotalCount", 0, exact with { TotalCount = 2 });
        Reject(Aliases, "TotalBytes", 0, exact with { TotalBytes = 55 });
        Reject(Aliases, "BuildBytes", 0, table:limits with { BuildBytes = 111 });
        Reject(Aliases, "ReferencedBytes", 0, table:limits with { ReferencedBytes = 167 });
        // Same header, different payload. Until the final producer completes
        // it is possible for the two blobs to alias. Reject before transfer.
        string changed = Aliases.Replace("return 1 + i", "return 2 + i", StringComparison.Ordinal);
        Reject(changed, "TotalCount", 6, exact with { TotalCount = 5, TotalBytes = 112 }, blame:"Last");
        Reject(changed, "TotalBytes", 6, exact with { TotalCount = 6, TotalBytes = 111 }, blame:"Last");
        var second = DataCompiler.FreezeCollections(Parse(changed), Stream.Null, new(Iterations:6),
            collectionLimits:exact with { TotalCount = 6, TotalBytes = 112 });
        Check(second.Index is { BlobCount:2 } && second.Query != null && second.Query.Pin != query.Pin,
            "Second unique payload not charged exactly once");

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { DataCompiler.FreezeCollections(tree, Stream.Null, cancellation:stop.Token); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { return count + 1; }
        throw new InvalidDataException("Canceled production succeeded");
    }
}
