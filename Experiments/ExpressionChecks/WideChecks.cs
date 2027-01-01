// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class WideChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("Record width: " + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + message);
    }

    public static void Run()
    {
        string fields = string.Concat(Enumerable.Range(0, 64).Select(i => $"int f{i};"));
        string source = $$"""
            namespace Cells;
            bool Valid(int n) { return n >= 0; }
            public record Checked { int n; requires Valid; }
            public record Row { {{fields}} Checked last; }
            public int main(Row row) {
                var amount = row.f0;
                var sum = 0;
                for (var i=0; i<2; i++) { sum=sum+amount; }
                return sum;
            }
            """;
        var tree = SyntaxTree.ParseGiveText(new SourceText(source, "Cells.gv"));
        var result = DataCompiler.AnalyzeGive(tree);
        var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
        var bytes = Encoding.UTF8.GetBytes(plan.Write());
        var decoded = ScalarPlan.Read(bytes);
        Require(decoded.Version == ScalarPlan.WideSchema && decoded.UsesIteration, "lost iteration or width");
        Require(decoded.Body.Steps.Where(s => s.Activity.Name.StartsWith("Field."))
            .Select(s => s.Activity.Name).SequenceEqual(["Field.0", "Field.64"]), "wrong input projections");
        Require(DataCompiler.BindGive(tree, GiveTextMode.Inline, replay: true).Diagnostics.Any(d => d.Code == "GV2004"),
            "historical reader admitted a wider input");
        Reject(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write().Replace(
            ScalarPlan.WideSchema, ScalarPlan.IterationSchema))), "old scalar version");

        var items = Enumerable.Range(0, 64).ToDictionary(i => $"f{i}", i => (object)(42 + i));
        PublishedRecord Row(int n) => new("Row", new Dictionary<string, object>(items)
        {
            ["last"] = new PublishedRecord("Checked", new Dictionary<string, object> { ["n"] = n })
        });
        foreach (bool proof in new[] { false, true })
        {
            object Run(PublishedRecord row) => proof ? ScalarRunner.Run(decoded, row) : ScalarRunner.RunChecked(decoded, row);
            Require(Equals(84, Run(Row(1))), "unrelated input changed the result");
            try { Run(Row(-1)); throw new Exception("Skipped validator of unprojected child."); }
            catch (ContractException) { }
            items["f63"] = "mistyped";
            Reject(() => Run(Row(0)), "malformed unprojected input");
            items["f63"] = 105;
        }

        var linked = ScalarComposition.Create([new("Twice", plan)], [new("Cells.Twice", ["Twice"])]);
        var wire = linked.Write();
        Require(linked.Version == ScalarComposition.WideSchema && linked.UsesIteration &&
            ScalarComposition.Read(Encoding.UTF8.GetBytes(wire)).Write() == wire, "composition");
        Reject(() => ScalarComposition.Read(Encoding.UTF8.GetBytes(wire.Replace(
            ScalarComposition.WideSchema, ScalarComposition.IterationSchema))), "old composition version");

        string args = string.Join(',', Enumerable.Repeat("n", 65));
        string unit = $"namespace App; public record Price{{{fields} int last;}} " +
            $"int Read(Price row){{return row.last;}} public int main(int n){{return Read(Price({args}));}}";
        var retained = new GivePackage([new(unit, "App.gv")]).Model;
        var pruned = new GivePackage([new("namespace App; public int main(int n){return n;}", "App.gv")], library: linked).Model;
        Require(pruned.Library == null && pruned.Version != EntryPackage.WideSchema, "unused embedded signature");
        foreach (var model in new[] { retained, new EntryPackage(retained.Definitions, retained.Exports, library: linked),
            new EntryPackage(pruned.Definitions, pruned.Exports, library: linked) })
        {
            var read = EntryPackage.Read(model.Write());
            Require(read.Version == EntryPackage.WideSchema && read.Write().SequenceEqual(model.Write()), "entry version");
            var entry = read.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("unexpected authority"));
            Require(Equals(17, runner.Run([17])) && Equals(17, runner.RunChecked([17])), "retained last field");
            Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(read.Write())
                .Replace(EntryPackage.WideSchema, read.OperationsVersion))), "old entry version");
        }
        Console.WriteLine("PASS wide inputs, unused child validator, sparse projections, iteration and three version boundaries");
    }
}
