// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LoopSubstitutionChecks
{
    private const string LocalId = "private T Id<T>(T x){return x;}";
    private const string Kit = "namespace Kit;public T Id<T>(T x){return x;}" +
        "public record Series<T>{T[] values;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse(string source, string code, string label, string? token = null)
        {
            try { _ = new GivePackage([new SourceText(source, label + ".gv")], entries: ["App.main"]); }
            catch (InvalidDataException error) when (error.InnerException is GiveSourceError issue)
            {
                Check(issue.Issue.Code == code && issue.File.Path == label + ".gv", error.Message);
                if (token != null)
                    Check(issue.Issue.Span.Start == source.LastIndexOf(token, StringComparison.Ordinal) &&
                        issue.Issue.Span.Length == token.Length, error.Message);
                return;
            }
            throw new Exception("Accepted " + label);
        }
        var library = new SourceText(Kit, "Kit.gv");
        var module = GiveModule.Create("Kit", [library]);
        static int SumTo(int n) => n * (n - 1) / 2;
        var cases = new (string Label, string Body, bool Imported, Func<int, int> Expected, Func<int, int> Visits)[]
        {
            ("foreach local", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){sum+=Id(item);}return sum;", false, n => n, _ => 1),
            ("foreach typed", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(int item in xs){sum=Id(item);}return sum;", false, n => n, _ => 1),
            ("foreach alias", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){var value=item;sum+=Id(value);}return sum;", false, n => n, _ => 1),
            ("for accumulation", "var sum=0;for(var i=0;i<n;i++){sum+=Id(i);}return sum;",
                false, SumTo, n => n),
            ("for assignment", "var sum=0;for(int i=0;i<n;i++){sum=Id(i);}return sum;",
                false, n => n == 0 ? 0 : n - 1, n => n),
            ("guarded foreach", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){if(item>0){sum=Id(item);}}return sum;",
                false, n => n > 0 ? n : 0, _ => 1),
            ("guarded for", "var sum=0;for(var i=0;i<n;i++){if(i>0){sum=Id(i);}}return sum;",
                false, n => n > 1 ? n - 1 : 0, n => n),
            ("indexed operand", "var xs=Append(int[](),n);var sum=0;" +
                "for(var i=0;i<Count(xs);i++){sum+=Id(xs[i]);}return sum;", false, n => n, _ => 1),
            ("alpha type formal", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var T in xs){sum+=Id(T);}return sum;", false, n => n, _ => 1),
            ("source before item", "var sum=0;foreach(var item in Append(int[](),Id(n))){" +
                "sum+=Id(item);}return sum;", false, n => n, _ => 1),
            ("nested index and item", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){for(var i=0;i<2;i++){sum+=Id(item)+Id(i);}}return sum;",
                false, n => 2*n+1, _ => 3),
            ("nested counted loops", "var sum=0;for(var i=0;i<n;i++){" +
                "for(var j=0;j<i;j++){sum+=Id(j);}}return sum;",
                false, n => n*(n-1)*(n-2)/6, n => n+SumTo(n)),
            ("break after tested item", "var sum=0;for(var i=0;i<n;i++){" +
                "if(i==2){break;}sum+=Id(i);}return sum;",
                false, n => n > 1 ? 1 : 0, n => Math.Min(n, 3)),
            ("loop index endpoint", "var xs=Append(int[](),n);var sum=0;" +
                "for(var i=0;i<Count(xs);i++){sum+=xs[Id(i)];}return sum;",
                false, n => n, _ => 1),
            ("interpolated loop call", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){sum+=Length($\"{Id(item)}\");}return sum;",
                false, _ => 1, _ => 1),
            ("foreach imported", "var xs=Append(int[](),n);var sum=0;" +
                "foreach(var item in xs){sum+=Id(item);}return sum;", true, n => n, _ => 1),
            ("for imported index", "var xs=Append(int[](),n);var sum=0;" +
                "for(var i=0;i<Count(xs);i++){sum+=Id(xs[i]);}return sum;", true, n => n, _ => 1),
            ("template projection", "var xs=Append(int[](),n);var series=Series<int>(xs);var sum=0;" +
                "foreach(var item in series.values){sum+=Id(item);}return sum;", true, n => n, _ => 1)
        };
        void Observe(Func<IterationOptions, object> run, int expected, int visits, string label)
        {
            int seen = 0;
            var options = new IterationOptions(16, e => { if (e.Phase == IterationPhase.Visit) seen++; });
            object result = run(options);
            Check(Equals(result, expected) && seen == visits,
                $"{label}: got {result}/{seen}, expected {expected}/{visits}");
        }
        foreach (var item in cases)
        {
            string prefix = item.Imported ? "namespace App;import Kit;" : "namespace App;" + LocalId;
            var app = new SourceText(prefix + "public int main(int n){" + item.Body + "}", item.Label + ".gv");
            var explicitApp = new SourceText(prefix + "public int main(int n){" +
                item.Body.Replace("Id(", "Id<int>(", StringComparison.Ordinal) + "}", app.Path);
            var tree = SyntaxTree.ParseGiveText(app);
            Check(tree.ToFullString() == app.Text && tree.Root.DescendantNodes().OfType<InvocationSyntax>()
                .Any(c => c.Name.Text == "Id" && c.TypeArgument == null), item.Label + " source syntax changed");
            byte[] package = item.Imported
                ? new GivePackage([app], modules: [module], entries: ["App.main"]).Model.Write()
                : new GivePackage([app], entries: ["App.main"]).Model.Write();
            byte[] explicitPackage = item.Imported
                ? new GivePackage([explicitApp], modules: [module], entries: ["App.main"]).Model.Write()
                : new GivePackage([explicitApp], entries: ["App.main"]).Model.Write();
            Check(package.SequenceEqual(explicitPackage), item.Label + " explicit/omitted wire mismatch");
            if (item.Imported)
            {
                byte[] direct = new GivePackage([app, library], entries: ["App.main"]).Model.Write();
                Check(package.SequenceEqual(direct), item.Label + " source/pin mismatch");
            }
            var implicitPlan = item.Imported ? GiveModule.Link(tree, [module]).Plan().Scalar
                : DataCompiler.BindGive(tree).Plan().Scalar;
            var explicitPlan = item.Imported
                ? GiveModule.Link(SyntaxTree.ParseGiveText(explicitApp), [module]).Plan().Scalar
                : DataCompiler.BindGive(SyntaxTree.ParseGiveText(explicitApp)).Plan().Scalar;
            Check(implicitPlan != null && explicitPlan != null && implicitPlan.Write() == explicitPlan.Write(),
                item.Label + " scalar plan mismatch");
            var plan = implicitPlan ?? throw new Exception(item.Label + " missing scalar plan");
            var runner = new EntryRunner(EntryPackage.Read(package).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (int n in new[] { 0, 1, 3 })
            {
                int answer = item.Expected(n), visits = item.Visits(n);
                Observe(o => ScalarRunner.RunChecked(plan, n, default, o), answer, visits,
                    item.Label + " scalar checked");
                Observe(o => ScalarRunner.Run(plan, n, default, o), answer, visits,
                    item.Label + " scalar guided");
                Observe(o => runner.RunChecked([n], default, o), answer, visits,
                    item.Label + " retained checked");
                Observe(o => runner.Run([n], default, o), answer, visits,
                    item.Label + " retained guided");
            }
        }
        Refuse("namespace App;" + LocalId + "public int main(int n){var xs=Append(int[](),n);" +
            "var Id=4;var sum=0;foreach(var item in xs){sum+=Id(item);}return sum;}",
            "MS5104", "helper name shadowed by caller variable");
        const string open = "namespace App;" + LocalId + "private T Echo<T>(T x){return Id(x);}" +
            "public int main(int n){return Echo<int>(n);}";
        byte[] Forward(string code) =>
            new GivePackage([new SourceText(code, "Echo.gv")], entries: ["App.main"]).Model.Write();
        var forwarded = Forward(open);
        Check(forwarded.SequenceEqual(Forward(open.Replace("Id(x)", "Id<T>(x)"))), "Open call changed the plan");
        var echo = new EntryRunner(EntryPackage.Read(forwarded).Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        foreach (int n in new[] { -1, 0, 7 })
            Check(echo.RunChecked([n]).Equals(n) && echo.Run([n]).Equals(n), "Forwarded value changed");
        Refuse(open.Replace("Id(x)", "Id()"), "GV2082", "missing open input", "Id");
        Refuse(open.Replace("Id(x)", "Id(x,x)"), "GV2082", "extra open input", "Id");

        // A name outside its loop fails at the use, before a call can match it.
        // In scope, incompatible arguments fail at the generic helper instead.
        foreach (var (name, loop) in new[]
        {
            ("item", "var xs=Append(int[](),n);foreach(var item in xs)"),
            ("i", "for(var i=0;i<n;i++)")
        })
        {
            string caller = "public int main(int n){" + loop + "{var value=Id(" + name + ");}return ";
            foreach (var call in new[] { "Id", "Id<int>" })
                Refuse("namespace App;" + LocalId + caller + call + "(" + name + ");}",
                    "MS5105", name + (call == "Id" ? " inferred use after loop" : " explicit use after loop"), name);
            Refuse("namespace App;private T Same<T>(T x,T y){return x;}public int main(int n){" +
                loop + "{var value=Same(" + name + ",true);}return n;}",
                "GV2084", "conflicting inputs for " + name, "Same");
        }
        Console.WriteLine($"PASS {checks} loop substitution checks");
    }
}
