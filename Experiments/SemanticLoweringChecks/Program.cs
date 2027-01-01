// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

internal static partial class Program
{
    private static int checks;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
    }

    private static SyntaxTree Parse(string source, string path = "Layers.gv") =>
        SyntaxTree.ParseGiveText(new SourceText(source, path));

    private static EntryPackage RequireModel(GiveCompilation compilation) =>
        compilation.Model ?? throw new Exception(string.Join("\n", compilation.Diagnostics));

    private static EntryPackage Reopen(EntryPackage model, ModelProfile profile)
    {
        var wire = model.Write();
        var reopened = EntryPackage.Read(wire);
        var verified = new CheckedModel(reopened, profile);
        var text = ModelText.Write(verified);
        var compact = CompactModel.Write(verified);
        var listing = ModelText.Read(text, profile);
        var binary = CompactModel.Read(compact, profile);
        Check(wire.SequenceEqual(reopened.Write()), "Unstable package");
        Check(wire.SequenceEqual(listing.Package.Write()), "Listing changed the model");
        Check(wire.SequenceEqual(binary.Package.Write()), "Compact encoding changed the model");
        Check(text.SequenceEqual(ModelText.Write(binary)) && compact.SequenceEqual(CompactModel.Write(listing)),
            "Model codecs disagree");
        return binary.Package;
    }

    private static void Expect(EntryPackage model, string entry, params (int Input, object Expected)[] cases)
    {
        var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        Expect(entry, (n, prepared) => prepared ? runner.Run([n]) : runner.RunChecked([n]), cases);
    }

    private static void Expect(string entry, Func<int, bool, object> run, params (int Input, object Expected)[] cases)
    {
        foreach (var (input, expected) in cases)
        foreach (bool prepared in new[] { false, true })
        {
            object actual;
            try { actual = run(input, prepared); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
            Check(actual.Equals(expected), $"{entry}({input}), prepared={prepared}, expected {expected}, got {actual}");
        }
    }

    private static void Main()
    {
        Depth();
        ResultProjections();
        BoundCalls();
        OrdinaryCalls();
        NestedModel();
        NestedSource();
        InvalidSource();
        RecordInput();
        WideInput();
        Console.WriteLine($"PASS {checks} semantic lowering and nested value checks");
    }

    private static void Depth()
    {
        foreach (int depth in new[] { 1, 3, RecordLayout.OriginalDepth + 1, RecordLayout.MaxDepth - 1, RecordLayout.MaxDepth })
        {
            var top = $"Layer{depth}";
            var source = new StringBuilder("namespace Layers;\n");
            for (int i = depth; i > 1; i--)
                source.AppendLine($"record Layer{i} {{ Layer{i-1} child; }}");
            source.AppendLine("record Layer1 { int value; int other; }");
            source.AppendLine($"private {top} Make(int n) {{");
            source.AppendLine("var r1 = Layer1(41, 18/n);");
            for (int i = 2; i <= depth; i++)
                source.AppendLine($"var r{i} = Layer{i}(r{i-1});");
            source.AppendLine($"return r{depth}; }}");
            var path = string.Concat(Enumerable.Repeat(".child", depth - 1)) + ".value";
            source.AppendLine($"public int Plain(int n) {{ return Make(n){path}; }}");
            source.AppendLine($"public int Error(int n) {{ return Attempt(Make(n)).error; }}");
            source.AppendLine($"public int Read(int n) {{ return Attempt(Make(n)).value{path}; }}");
            source.AppendLine($"private int Good({top} x) {{ return x{path}; }}");
            source.AppendLine("private int Bad(int e) { return 0-e; }");
            source.AppendLine("public int Match(int n) { return Resolve(Attempt(Make(n)), Good, Bad); }");
            var model = Reopen(RequireModel(new GiveCompilation([Parse(source.ToString())])), ModelProfile.RecoveryEntries);
            Expect(model, "Layers.Plain", (0, 41), (3, 41));
            Expect(model, "Layers.Error", (0, 2), (3, 0));
            Expect(model, "Layers.Read", (0, ScalarFailure.Contract), (3, 41));
            Expect(model, "Layers.Match", (0, -2), (3, 41));

            // Passing the wrapper to another definition really does require
            // one additional level on the wire. A direct projection does not.
            if (depth < RecordLayout.MaxDepth - 1) continue;
            source.AppendLine($"private int Inspect({top}Result r) {{ return r.value{path}; }}");
            source.AppendLine("public int Forward(int n) { return Inspect(Attempt(Make(n))); }");
            var forwarded = new GiveCompilation([Parse(source.ToString())]);
            if (depth < RecordLayout.MaxDepth)
                Expect(Reopen(RequireModel(forwarded), ModelProfile.RecoveryEntries),
                    "Layers.Forward", (0, ScalarFailure.Contract), (3, 41));
            else
                Check(forwarded.Model == null && forwarded.Diagnostics is [{ Diagnostic.Code: "MS5299" } issue] &&
                    issue.Diagnostic.Message.Contains($"Record nesting exceeds {RecordLayout.MaxDepth} levels.", StringComparison.Ordinal),
                    "A stored result exceeded the representation limit");
        }
    }

    private static void ResultProjections()
    {
        const string declarations = """
            namespace Layers;
            record Part { int cost; int units; }
            record Box { int key; Part part; }
            record Receipt { int ok; int error; Box value; }
            private Box Quote(int n) { return Box(17, Part(5, 10/n)); }
            """;
        foreach (var (body, zero) in new (string, object)[]
        {
            ("return Receipt(0,2,Quote(n)).value.part.cost;", 5),
            ("return Attempt(Quote(n)).value.part.cost;", ScalarFailure.Contract),
            ("var r=Attempt(Quote(n));var total=0;for(int i=0;i<1;i++){total+=r.value.part.cost;}return total;",
                ScalarFailure.Contract),
            ("var r=Attempt(Quote(n));return if(r.ok){r.value.part.cost}else{r.error};", 2)
        })
        {
            var tree = Parse(declarations + "public int main(int n){" + body + "}");
            var binding = DataCompiler.BindGive(tree);
            var analysis = binding.Plan();
            var scalar = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var model = RequireModel(new GiveCompilation([tree]));
            var profile = model.UsesRecovery ? ModelProfile.RecoveryEntries : ModelProfile.OwnedEntries;
            Expect(Reopen(model, profile), "Layers.main", (0, zero), (2, 5));
            Expect(body, (n, prepared) => prepared ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n),
                (0, zero), (2, 5));
        }
    }
}
