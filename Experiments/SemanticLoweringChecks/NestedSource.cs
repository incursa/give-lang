// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

internal static partial class Program
{
    private const string Products = """
        namespace Parcels;
        private record Part { int count; int spare; requires Nonnegative; }
        private bool Nonnegative(int count, int spare) { return count >= 0; }
        private record Tray { Part left; long label; Part right; }
        private record Parcel { int id; Tray tray; }
        private Parcel Make(int n) {
            return Parcel(90, Tray(Part(11, 12/n), Widen(5), Part(n, 17/n)));
        }
        private int Read(Parcel x) { return x.tray.right.count; }
        """;

    private static void NestedSource()
    {
        // The final projection must keep its own validation and leave the
        // unrelated divisions dormant, including across a whole-value capture.
        (int, object)[] counts = [(0, 0), (7, 7), (-1, ScalarFailure.Contract)];
        Both("return Make(n).tray.right.count;", ModelProfile.OwnedEntries, counts);
        Both("return Make(n).tray.left.count;", ModelProfile.OwnedEntries, (0, 11), (-1, 11));
        Both("return Make(n).tray.right.spare;", ModelProfile.OwnedEntries,
            (0, ScalarFailure.DivisionByZero), (2, 8), (-1, ScalarFailure.Contract));
        Both("""
            var choose=(int k)=>{if(k>0){return Make(n);}return Make(11);};
            return choose(1).tray.right.count;
            """, ModelProfile.OwnedEntries, counts);
        Both("""
            var parcel=Make(n);
            var total=0;
            for(var i=0;i<1;i++){total+=Read(parcel);}
            return total;
            """, ModelProfile.LoopEntries, counts);
        Both("""
            var parcel=Make(11);
            for(var i=0;i<2;i++){parcel=Make(n);}
            return parcel.tray.right.count;
            """, ModelProfile.BlockEntries, counts);
        Both("""
            var rows=Append(Parcel[](),Make(11));
            var updated=ReplaceAt(rows,0,Make(n));
            return updated[0].tray.right.count;
            """, ModelProfile.LengthEntries, counts);
        Both("""
            var rows=Append(Parcel[](),Make(n));
            return rows[1].tray.right.count;
            """, ModelProfile.LengthEntries, (0, ScalarFailure.Bounds), (7, ScalarFailure.Bounds));

        // The selected alternative follows a complete, inactive parcel.
        // Its slot depends on the full width of that earlier alternative.
        const string route = "private union Route { Whole(Parcel parcel); Selected(Part part); }";
        Run(route, """
            var route=Route.Selected(Make(n).tray.right);
            return route switch { Whole(p)=>Read(p), Selected(child)=>child.count };
            """, ModelProfile.OwnedEntries, counts);

        static void Both(string body, ModelProfile profile, params (int, object)[] cases) =>
            Run("", body, profile, cases);

        static void Run(string definitions, string body, ModelProfile profile, (int, object)[] cases)
        {
            var tree = Parse(Products + definitions + "public int main(int n){" + body + "}");
            var plan = DataCompiler.BindGive(tree).Plan();
            var scalar = plan.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", plan.Diagnostics));
            var read = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var model = Reopen(RequireModel(new([tree])), profile);
            Expect(model, "Parcels.main", cases);
            Expect(body, (n, prepared) => prepared ? ScalarRunner.Run(read, n) : ScalarRunner.RunChecked(read, n), cases);
        }
    }

    private static void InvalidSource()
    {
        const string declarations = Products + """
            private record Twin { int count; int spare; }
            private record Other { Part left; long label; Twin right; }
            private int Wrong(Twin p) { return p.count; }
            private int Error(int e) { return e; }
            private Part Good(Part p) { return p; }
            private Twin Bad(int e) { return Twin(e,0); }
            """;
        foreach (var (expression, code, at) in new[]
        {
            ("Tray(Part(1,2),Widen(3),Twin(4,5)).right.count", "MS5108", "Twin(4,5)"),
            ("Parcel(1,Other(Part(1,2),Widen(3),Twin(4,5))).id", "MS5108", "Other(Part(1,2),Widen(3),Twin(4,5))"),
            ("Make(n).tray.right.missing", "MS5100", "missing"),
            ("Wrong(Make(n).tray.right)", "MS3058", "Make(n).tray.right"),
            ("Resolve(Attempt(Part(n,0)),Wrong,Error)", "GV2013", "Resolve(Attempt(Part(n,0)),Wrong,Error)"),
            ("Resolve(Attempt(Part(n,0)),Good,Bad).count", "GV2013", "Resolve(Attempt(Part(n,0)),Good,Bad)")
        })
        {
            var tree = Parse(declarations + "public int main(int n){return " + expression + ";}");
            var binding = DataCompiler.BindGive(tree);
            Check(binding.Diagnostics.Any(d => d.Code == code && tree.SourceText.Text.Substring(d.Span.Start, d.Span.Length) == at),
                $"Expected {code} at {at}, got {string.Join("\n", binding.Diagnostics)}");
            Refuse(new([tree]), code);
        }

        foreach (var (invalid, code) in new[]
        {
            ("record A{A next;}", "GV2004"),
            ("record A{B b;}record B{C c;}record C{A a;}", "GV2004"),
            ("record A{int duplicate;int duplicate;}", "GV2004"),
            ("record A{Missing child;}", "GV4004")
        })
        {
            var tree = Parse("namespace Invalid;" + invalid + "public int main(int n){return n;}");
            Check(DataCompiler.BindGive(tree).Diagnostics.Any(d => d.Code == "GV2004"), "Invalid local layout " + invalid);
            // A package checks visibility before binding a missing field type.
            Refuse(new([tree]), code);
        }
    }

    private static void RecordInput()
    {
        // Process inputs owe every nested validator, even on an unused sibling.
        var input = Parse(Products + "public int main(Parcel x){return x.tray.right.count;}");
        var plan = DataCompiler.BindGive(input).Plan();
        var scalar = plan.Scalar ?? throw new Exception(string.Join("\n", plan.Diagnostics));
        var read = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        Check(read.InputLayout is { } layout && layout.Leaves.SequenceEqual(["int", "int", "int", "long", "int", "int"]) &&
            layout.LeafPath(4) == "tray.right.count", "Lost mixed-width input layout");
        static PublishedRecord Part(int n) => new("Part", new Dictionary<string, object> { ["count"] = n, ["spare"] = 17 });
        static PublishedRecord Parcel(int n) => new("Parcel", new Dictionary<string, object>
        {
            ["tray"] = new PublishedRecord("Tray", new Dictionary<string, object>
            {
                ["right"] = Part(9), ["label"] = 123L, ["left"] = Part(n)
            }),
            ["id"] = 5
        });
        Expect("input checks", (n, prepared) => prepared ? ScalarRunner.Run(read, Parcel(n)) : ScalarRunner.RunChecked(read, Parcel(n)),
            (0, 9), (-1, ScalarFailure.Contract), (5, 9));
    }

    private static void WideInput()
    {
        const int half = 512;
        string fields = string.Concat(Enumerable.Range(0, half).Select(i => $"int f{i};"));
        string declarations = "namespace Wide;record Block{" + fields + "}record Pair{Block left;Block right;}";
        var tree = Parse(declarations + $"public int main(Pair p){{return p.right.f{half - 1};}}");
        var plan = DataCompiler.BindGive(tree).Plan();
        var scalar = plan.Scalar ?? throw new Exception(string.Join("\n", plan.Diagnostics));
        var read = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        int last = (2 * half) - 1;
        Check(read.InputLayout is { } layout && layout.Leaves.Length == (2 * half) &&
            layout.LeafPath(last) == $"right.f{half - 1}", "Wrong final input leaf");
        Check(read.Body.Steps.Any(s => s.Activity.Name == $"Field.{last}"), "Lost the last projection");
        PublishedRecord Block(int start) => new("Block",
            Enumerable.Range(0, half).ToDictionary(i => $"f{i}", i => (object)(start + i)));
        var input = new PublishedRecord("Pair", new Dictionary<string, object>
            { ["right"] = Block(half), ["left"] = Block(0) });
        Check(Equals(ScalarRunner.RunChecked(read, input), last) && Equals(ScalarRunner.Run(read, input), last),
            "Wrong value after a wide sibling");
        var recursive = Parse(declarations.Replace("Block right;", "Pair right;") +
            "public int main(int n){return n;}");
        Refuse(new([recursive]), "GV2004");
    }
}
