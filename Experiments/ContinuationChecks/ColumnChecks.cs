// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class ContinuationChecks
{
    // Four independent captures would require 256 data columns before
    // accounting for lengths, state or the iteration index.
    private static SourceText Columns(string loop, bool scoped)
    {
        string code = $$"""
            record Part { int a; int b; int c; int d; int e; int f; int g; int h; }
            record Row { Part a; Part b; Part c; Part d; Part e; Part f; Part g; Part h; }

            Row[] Rows(int value) {
                var first = Part(value,1/(value-value),0,0,0,0,0,0);
                var last = Part(0,0,0,0,0,0,0,value+20);
                return Append(Row[](),Row(first,first,first,first,first,first,first,last));
            }

            int Total(Row[] red, Row[] blue, Row[] green, Row[] yellow, int n) {
                var sum = 0;
                {{loop}}
                return sum;
            }

            int main(int n) { return Total(Rows(1),Rows(2),Rows(3),Rows(4),n); }
            """;
        return new(scoped ? "namespace Colors;\n" + code.Replace("int main(", "public int main(") : code, "Columns.gv");
    }

    private const string AddColumns = "sum = sum + red[i].a.a + blue[i].h.h + green[i].a.a + yellow[i].h.h;";
    private const string EachIndex = "for (var i = 0; i < n; i++)";

    private static void ReadColumns(bool scoped, string loop, bool stops = false, bool fault = false)
    {
        var source = Columns(loop, scoped);
        var tree = SyntaxTree.ParseGiveText(source);
        Require(tree.Diagnostics.IsEmpty && tree.ToFullString() == source.Text, "Invalid column fixture.");
        string name;
        EntryPackage package;
        if (scoped)
        {
            name = "Colors.main";
            var compilation = new GiveCompilation([tree], entries: [name]);
            package = compilation.Model ?? throw new InvalidOperationException(string.Join("\n", compilation.Diagnostics));
        }
        else
        {
            var analysis = DataCompiler.ObserveApplication(tree, out var sites);
            var plan = analysis.Transform ?? throw new InvalidOperationException(string.Join("\n", analysis.Diagnostics));
            name = plan.Name;
            package = plan.Package;
            int at = source.Text.IndexOf("yellow[i]", StringComparison.Ordinal);
            Require(package.Definitions.Any(d => d.Plan.Steps.Any(s =>
                s.Activity.Name == "CountReplace" && sites.For(d.Plan)[s.Activity.Id - 1] == new TextSpan(at, 9))),
                "Lost the bounds site of the last column.");
        }

        var step = package.Definitions.Single(d =>
            d.Plan.Steps[d.Plan.Result - 1].Activity.Name is "IterationResult" or "BlockResult");
        Require(step.Plan.Steps.Count(s => s.Activity.Form == Form.Argument) <= 10,
            "Expected the state, index and at most four pairs of column and length.");
        var runner = Reopen(package, name);
        foreach (bool check in new[] { true, false })
        {
            object Run(int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
            Require(Run(0).Equals(0), "Empty loop demanded a captured column.");
            if (fault) Reject<DivideByZeroException>(() => Run(1));
            else
            {
                Require(Run(1).Equals(50), "Selected the wrong column or receiver.");
                if (stops) Require(Run(2).Equals(50), "Read past an early exit.");
                else Reject<ArgumentOutOfRangeException>(() => Run(2));
            }
            Require(Run(0).Equals(0), "A failed column read escaped its invocation.");
        }
    }

    private static void CheckWholeRows(bool scoped)
    {
        // Passing the four complete rows still has to fit the model.
        const string loop = EachIndex + " { sum = sum + Read(red[i]) + Read(blue[i]) + Read(green[i]) + Read(yellow[i]); }";
        var source = Columns(loop, scoped);
        var tree = SyntaxTree.ParseGiveText(new SourceText(source.Text + """

            int ReadPart(Part p) { return p.a+p.b+p.c+p.d+p.e+p.f+p.g+p.h; }
            int Read(Row r) { return ReadPart(r.a)+ReadPart(r.b)+ReadPart(r.c)+ReadPart(r.d)+ReadPart(r.e)+ReadPart(r.f)+ReadPart(r.g)+ReadPart(r.h); }
            """, source.Path));
        Require(tree.Diagnostics.IsEmpty, "Invalid whole-row fixture.");
        string name = scoped ? "Colors.main" : "Program.main";
        var package = scoped ? new GiveCompilation([tree], entries: [name]).Model
            : DataCompiler.ObserveApplication(tree, out _).Transform?.Package;
        var runner = Reopen(package ?? throw new Exception("Missing whole-row model"), name);
        Require(runner.Run([0]).Equals(0) && runner.RunChecked([0]).Equals(0), "Forced unused columns.");
        Reject<DivideByZeroException>(() => runner.Run([1]));
        Reject<DivideByZeroException>(() => runner.RunChecked([1]));
    }

    private static void CheckOrderedColumns()
    {
        var log = new SourceText("namespace Log; ordered audit int Write(int i); " +
            "public int Observe(int i) { return Write(i); }", "Log.gv");
        var file = Columns(EachIndex + " { var observed = Observe(i); " + AddColumns + " }", true);
        var source = new SourceText(file.Text.Replace("namespace Colors;", "namespace Colors; import Log;"), file.Path);
        var package = new GivePackage([log, source], entries: ["Colors.main"]).Model;
        var write = new HostBinding(new("host.Log.Write", ["int"], "int", Effect.Ordered, "audit"), "audit");
        var entry = EntryPackage.Read(package.Write()).Link(["Colors.main"], [write])["Colors.main"];
        foreach (bool check in new[] { true, false })
        {
            var visits = new List<int>();
            var runner = new EntryRunner(entry, (binding, args) =>
            {
                Require(binding.Contract.Name == write.Contract.Name, "Unexpected operation.");
                int value = (int)args.Single();
                visits.Add(value);
                return value;
            });
            object Run(int n, int limit)
            {
                visits.Clear();
                var options = new IterationOptions(limit);
                return check ? runner.RunChecked([n], default, options) : runner.Run([n], default, options);
            }
            Require(Run(0, 0).Equals(0) && visits.Count == 0, "Observed an empty loop.");
            Reject<IterationLimitException>(() => Run(2, 1));
            Require(visits.SequenceEqual([0]), "Observed an extra visit beyond the limit.");
            Reject<ArgumentOutOfRangeException>(() => Run(2, 2));
            Require(visits.SequenceEqual([0, 1]), "Lost the ordered prefix of a faulting visit.");
            Require(Run(1, 1).Equals(50) && visits.SequenceEqual([0]), "Replay changed the ordered result.");
        }
    }

    private static void ColumnChecks(Action<string, Action> test)
    {
        test("ordered operations survive projection and interruption", CheckOrderedColumns);
        foreach (bool scoped in new[] { false, true })
        {
            string mode = scoped ? "scoped" : "standalone";
            test($"{mode} indexed update captures four nested columns",
                () => ReadColumns(scoped, EachIndex + " { " + AddColumns + " }"));
            test($"{mode} block preserves the exit before a missing row",
                () => ReadColumns(scoped, EachIndex + " { if (i == 1) { break; } " + AddColumns + " }", stops: true));
            test($"{mode} foreach projects the item and three captures", () => ReadColumns(scoped,
                "var items = if (n == 0) { Row[]() } else { red }; " +
                "foreach (var row in items) { var i = 0; " + AddColumns.Replace("red[i]", "row") + " }", stops: true));
            test($"{mode} demanded sibling still faults",
                () => ReadColumns(scoped, EachIndex + " { " + AddColumns.Replace("red[i].a.a", "red[i].a.b") + " }", fault: true));
            test($"{mode} whole rows still need every capture", () => CheckWholeRows(scoped));
        }
    }
}
