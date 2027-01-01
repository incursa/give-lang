// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("LocalReferences.Reduction")] private sealed record Reduction(string Kind, int First, int End, int Arity);
    [GiveRecord("LocalReferences.Input")] private sealed record Input(string Source, Reduction[] Rows);
    [GiveRecord("LocalReferences.Use")] private readonly record struct Use(int Token, int Symbol, int Declaration, int Level);
    [GiveRecord("LocalReferences.Report")] private sealed record Report(int[] Preorder, Use[] Names, int[] FirstTokens);
    [GiveRecord("LocalReferences.Edit")] private sealed record Edit(Reduction[] Before, int Node, Reduction[] Source, int Replacement);
    [GiveRecord("LocalReferences.Revision")] private sealed record Revision(Reduction[] Original, Reduction[] Revised);

    private static void Frontend(string filter)
    {
        var stack = Source("Stack");
        var text = Source("Positions");
        var lexer = Source("Lexer");
        var assemble = Source("Assemble");
        var parser = Source("Parser");
        var frontend = Source("Frontend");
        var stacks = GiveModule.Create("Give.Stacks", [stack]);
        var positions = GiveModule.Create("Give.Text", [text]);
        var scanner = GiveModule.CreateWithImports("Frontend.Lexer", [lexer], [stacks, positions], new());
        var tokens = GiveModule.CreateWithImports("Frontend.Assemble", [assemble], [stacks, positions, scanner], new());
        var parse = GiveModule.CreateWithImports("Frontend.Parser", [parser], [stacks, positions, scanner, tokens], new());
        const string main = "Frontend.main";
        var package = new GivePackage([frontend], modules: [stacks, positions, scanner, tokens, parse], entries: [main]);
        var plan = EntryPackage.Read(package.Model.Write()).Link([main], [])[main];
        var runner = new EntryRunner(plan, (_, _) => throw new Exception("Unexpected host call"));
        Input Read(string source)
        {
            var json = (string)runner.RunChecked([source]);
            Check(runner.Run([source]).Equals(json), "Parser results differ");
            var result = JsonElement.Parse(json);
            Check(result.TryGetProperty("nodes", out var nodes), json);
            return new(source, nodes.EnumerateArray().Select(row =>
                new Reduction(row[0].GetString()!, row[1].GetInt32(), row[2].GetInt32(), row[3].GetInt32())).ToArray());
        }

        var forest = Source("Forest");
        var names = Source("NameTable");
        var index = Source("IndexedDictionary");
        var client = Source("LocalReferences");
        var sealedLibraries = GiveModule.ReadMany(new[] { stacks, positions, scanner, tokens,
            GiveModule.Create("Give.Forests", [forest]), GiveModule.Create("Give.NameTables", [names]),
            GiveModule.Create("Indexes", [index]) }.Select(Pin), new());
        if (filter == "locals")
        {
            LocalSlots(Read, [client, stack, text, lexer, assemble, forest, names, index], sealedLibraries);
            return;
        }
        if (filter is "calls" or "passes")
        {
            CallOrder(Read, [client, stack, text, lexer, assemble, forest, names, index], sealedLibraries);
            if (filter == "calls") return;
        }
        const string entry = "LocalReferences.InspectLocals";
        var direct = GivePackage.BindComponent<Input, Report>(entry,
            [client, stack, text, lexer, assemble, forest, names, index]);
        var pinned = GivePackage.BindComponent<Input, Report>(entry, [client], sealedLibraries);

        var shared = Read("int main(int Aa){var BB=Aa;{var x=BB+Aa;}return BB;}");
        var absent = Read("int main(){ {var x=1;} return x; }");
        var duplicate = Read("int main(){var x=1; var x=2; return x;}");
        var initializer = Read("int main(){var x=x;return x;}");
        var functions = Read("int f(int x){return x;}int g(){return x;}");
        string[] keys = ["Aa", "BB", .. Enumerable.Range(2, 15).Select(i => "key" + i)];
        var wide = Read("int main(){" + string.Concat(keys.Select(key => $"var {key}=1;")) +
            "return Aa+key16+BB+Aa;}");
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            Report Run(Input input) => strict ? component.RunChecked(input) : component.Run(input);
            void Reject(Input input, ScalarFailure failure)
            {
                var result = component.TryRun(input, strict);
                Check(result is ScalarResult<Report>.Failure error && error.Kind == failure,
                    $"Expected {failure}, got {result}");
            }
            var report = Run(shared);
            Check(report.Names.SequenceEqual([new Use(10, 0, 4, 1), new Use(16, 1, 8, 2),
                new Use(18, 0, 4, 1), new Use(22, 1, 8, 2)]), $"Unexpected names {string.Join(", ", report.Names)}");
            Check(report.FirstTokens.SequenceEqual([4, 8, 14]), "Lost a declaration without uses");
            Check(report.Preorder.SequenceEqual(Preorder(shared.Rows)), "Tree traversal differs");
            Check(Run(absent).Names is [{ Declaration: -1, Level: -1 }], "Name survived block exit");
            var local = Run(initializer);
            Check(local.FirstTokens is [6] && local.Names.SequenceEqual([new Use(8, 0, -1, -1), new Use(11, 0, 6, 2)]),
                "A declaration must remain invisible during its initializer");
            var separate = Run(functions);
            Check(separate.FirstTokens is [4] && separate.Names.SequenceEqual([new Use(8, 0, 4, 1), new Use(17, 0, -1, -1)]),
                "A spelling can survive a function boundary but its parameter cannot");
            var expanded = Run(wide);
            Check(expanded.FirstTokens.SequenceEqual(Enumerable.Range(0, keys.Length).Select(i => 6 + 5 * i)),
                "First positions changed on index growth");
            Check(expanded.Names.SequenceEqual([new Use(91, 0, 6, 2), new Use(93, 16, 86, 2),
                new Use(95, 1, 11, 2), new Use(97, 0, 6, 2)]), "Wrong binding after index growth");
            Reject(duplicate, ScalarFailure.Contract);
            Reject(shared with { Rows = [] }, ScalarFailure.Contract);
            Reject(shared with { Rows = shared.Rows[..^2] }, ScalarFailure.Contract);
            Reject(shared with { Rows = [shared.Rows[0] with { Arity = 1 }] }, ScalarFailure.Contract);
        }

        // Equal token widths let us compare the complete rows, including all
        // unchanged enclosing ranges, with an independent parse in each direction.
        var group = Read("int main(){return (1);}").Rows;
        var sum = Read("int main(){return 1+2;}").Rows;
        int grouped = Array.FindIndex(group, node => node.Kind == "Group");
        int binary = Array.FindIndex(sum, node => node.Kind == "Binary");
        Check(grouped >= 0 && binary >= 0, "Missing expression reductions");
        var editor = GivePackage.BindComponent<Edit, Revision>("LocalReferences.Revise", [client], sealedLibraries);
        foreach (bool strict in new[] { true, false })
        {
            foreach (var edit in new[] { new Edit(group, grouped, sum, binary), new Edit(sum, binary, group, grouped) })
            {
                var revision = strict ? editor.RunChecked(edit) : editor.Run(edit);
                Check(revision.Original.SequenceEqual(edit.Before), "Original tree changed");
                Check(revision.Revised.SequenceEqual(edit.Source), "Subtree edit and fresh parse differ");
            }
            var bad = editor.TryRun(new(group, grouped, sum, binary - 1), strict);
            Check(bad is ScalarResult<Revision>.Failure { Kind: ScalarFailure.Contract }, "Mismatched token interval");
        }
    }

    // Read postorder backwards. Recover children right to left, then visit left to right.
    private static int[] Preorder(Reduction[] rows)
    {
        int index = rows.Length;
        List<int> Read()
        {
            int id = --index;
            var result = new List<int> { id };
            for (int j = 0; j < rows[id].Arity; j++) result.InsertRange(1, Read());
            return result;
        }
        var order = Read();
        Check(index == 0, "Trailing roots in parser output");
        return order.ToArray();
    }
}
