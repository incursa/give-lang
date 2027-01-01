// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
internal static partial class ContinuationChecks
{
    private static SourceText Pages(int width, bool scoped, bool control, string index = "i")
    {
        int blocks = width / 8;
        string fields = string.Concat(Enumerable.Range(0, blocks).Select(i => $"Block {(char)('a' + i)}; ")) +
            string.Concat(Enumerable.Range(0, width % 8).Select(i => $"int extra{i}; "));
        string rest = string.Concat(Enumerable.Repeat(", r", blocks - 1)) + string.Concat(Enumerable.Repeat(", 0", width % 8));
        string code = $$"""
            record Block { int a; int b; int c; int d; int e; int f; int g; int h; }
            record Page { {{fields}} }

            Page First(Page[] pages, Page fallback) {
                var last = fallback.a;
                {{(control ? "var found = -1;" : "")}}
                for (var i = 0; i < Count(pages); i++) {
                    if (pages[i].a.a > last.a) { {{(control ? $"found = {index}; break;" : $"return pages[{index}];")}} }
                    last = pages[i].a;
                }
                {{(control ? "if (found >= 0) { return pages[found]; }" : "")}}
                return fallback;
            }

            int main(int n) {
                var r = Block(n,0,0,0,0,0,0,0);
                var page = Page(r{{rest}});
                var previous = Block(0,0,0,0,0,0,0,0);
                var fallback = Page(previous{{rest}});
                var pages = Page[]();
                if (n != 0) {
                    if (n != 1) { pages = Append(pages, fallback); }
                    pages = Append(pages, page);
                }
                return First(pages, fallback).a.a;
            }
            """;
        return new(scoped ? "namespace Readings;\n" + code.Replace("int main(", "public int main(") : code, "Pages.gv");
    }

    private static EntryPackage CompilePages(SourceText source, bool scoped, out string root)
    {
        var tree = SyntaxTree.ParseGiveText(source);
        Require(tree.Diagnostics.IsEmpty && tree.ToFullString() == source.Text, "Invalid page test source.");
        if (scoped)
        {
            root = "Readings.main";
            var compilation = new GiveCompilation([tree], entries: [root]);
            return compilation.Model ?? throw new InvalidOperationException(string.Join("\n", compilation.Diagnostics));
        }
        var bound = DataCompiler.BindGive(tree);
        Require(bound.Diagnostics.IsEmpty, string.Join("\n", bound.Diagnostics));
        var analysis = DataCompiler.ObserveApplication(tree, out var sites);
        var plan = analysis.Transform ?? throw new InvalidOperationException(string.Join("\n", analysis.Diagnostics));
        int start = source.Text.IndexOf("return pages[", StringComparison.Ordinal) + "return ".Length;
        var read = new TextSpan(start, source.Text.IndexOf(']', start) - start + 1);
        bool found = false;
        foreach (var definition in plan.Package.Definitions)
        {
            var spans = sites.For(definition.Plan);
            Require(spans.Count == definition.Plan.Steps.Length, "Lost loop operation spans.");
            found |= definition.Plan.Steps.Any(s => s.Activity.Name == "CountReplace" && spans[s.Activity.Id - 1] == read);
        }
        Require(found, "Lost the source of the returned row's bounds check.");
        root = plan.Name;
        return TransformPlan.Read(plan.Write()).Package;
    }

    private static void CheckPages(int width, bool scoped)
    {
        // Compare the explicit saved index with a direct early return.
        foreach (bool control in new[] { true, false })
        {
            var model = CompilePages(Pages(width, scoped, control), scoped, out var root);
            var states = model.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity)
                .Where(a => a.Name == "BlockState").ToArray();
            Require(states.Length > 0 && states.All(a => a.Inputs.Length <= 10), "Carried a whole page on each visit.");
            var loop = model.Definitions.Single(d => d.Plan.Steps[d.Plan.Result - 1].Activity.Name == "BlockResult");
            int columns = model.Definitions.Where(d => d.Name == loop.Name ||
                d.Name.StartsWith(loop.Name + ".", StringComparison.Ordinal)).SelectMany(d => d.Plan.Steps)
                .Count(s => s.Activity.Name.StartsWith("ColumnGet.", StringComparison.Ordinal));
            Require(columns < width, "A projected row still reads all columns in the loop.");
            var runner = Reopen(model, root);
            foreach (bool check in new[] { true, false })
            {
                int visits = 0;
                object Run(int n, int limit, CancellationToken token = default)
                {
                    visits = 0;
                    var options = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                    return check ? runner.RunChecked([n], token, options) : runner.Run([n], token, options);
                }
                foreach (var (n, expected) in new[] { (0, 0), (-1, 2), (1, 1), (5, 2) })
                    Require(Run(n, expected).Equals(Math.Max(0, n)) && visits == expected,
                        $"Unexpected result or visits at {n} with {width} fields.");
                Reject<IterationLimitException>(() => Run(5, 1));
                Require(visits == 1, "Visit limit changed.");
                Reject<OperationCanceledException>(() => Run(5, 2, new CancellationToken(true)));
                Require(Run(2, 2).Equals(2), "Recovery after interrupted read.");
            }
        }
    }

    private static void CheckIndex(string expression, bool scoped)
    {
        var source = Pages(64, scoped, false, expression);
        var package = CompilePages(source, scoped, out var root);
        var runner = Reopen(package, root);
        foreach (bool check in new[] { true, false })
        {
            object Run(int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
            Require(Run(0).Equals(0) && Run(-1).Equals(0), "Unused index was demanded.");
            if (expression == "i - 1")
            {
                Reject<ArgumentOutOfRangeException>(() => Run(1));
                Require(Run(5).Equals(0), "Returned the current row instead of its predecessor.");
            }
            else
            {
                Reject<DivideByZeroException>(() => Run(1));
                Reject<DivideByZeroException>(() => Run(5));
            }
            Require(Run(0).Equals(0), "A failed read leaked into a later call.");
        }
    }

    private static void CheckNestedGate(bool scoped)
    {
        var file = Pages(64, scoped, false);
        var source = new SourceText(file.Text.Replace("pages[i].a.a > last.a",
            "Count(Append(Block[](), pages[i + 1].h)) > last.a"), file.Path);
        var model = CompilePages(source, scoped, out var root);
        var runner = Reopen(model, root);
        foreach (bool check in new[] { true, false })
        {
            object Run(int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
            Require(Run(0).Equals(0), "Empty source shouldn't demand a row.");
            Reject<ArgumentOutOfRangeException>(() => Run(1));
            Require(Run(5).Equals(0), "The first visit should return the first page.");
        }
    }

    private static void CheckWideReturn(string alternative, bool scoped)
    {
        var file = Pages(64, scoped, false);
        var text = file.Text.Replace("return pages[i];", alternative);
        var tree = SyntaxTree.ParseGiveText(new SourceText(text, file.Path));
        Require(tree.Diagnostics.IsEmpty, "Invalid wide return fixture.");
        string name = scoped ? "Readings.main" : "Program.main";
        var package = scoped ? new GiveCompilation([tree], entries: [name]).Model
            : DataCompiler.ObserveApplication(tree, out _).Transform?.Package;
        var runner = Reopen(package ?? throw new Exception("Missing wide return model"), name);
        foreach (int n in new[] { 0, 1, 5 })
        {
            int expected = n == 5 && alternative.StartsWith("if", StringComparison.Ordinal) ? 0 : n;
            Require(runner.Run([n]).Equals(expected) && runner.RunChecked([n]).Equals(expected),
                "Lost mixed or computed return.");
        }
    }

    private static void WideReturns(Action<string, Action> test)
    {
        foreach (bool scoped in new[] { false, true })
        {
            string mode = scoped ? "scoped" : "standalone";
            foreach (int width in new[] { 54, 55, 64 })
                test($"{mode} return from {width} columns", () => CheckPages(width, scoped));
            foreach (string index in new[] { "i - 1", "i + 1 / (i - i)" })
                test($"{mode} guarded index {index}", () => CheckIndex(index, scoped));
            test($"{mode} length-only use of the final nested field", () => CheckNestedGate(scoped));
            test($"{mode} mixed exit stays a record", () => CheckWideReturn(
                "if (i == 0) { return pages[i]; } else { return fallback; }", scoped));
            test($"{mode} computed array stays inside the loop", () => CheckWideReturn(
                "var rows = Append(pages, fallback); return rows[i];", scoped));
        }
    }
}
