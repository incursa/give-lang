// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GuardedForeachChecks
{
    public static void Run()
    {
        const string series = "record Series<E>{E[] values;}";
        const string push = "Series<T> Push<T>(Series<T> xs,T item){return Series<T>(Append(xs.values,item));}";
        const string values = "T[] Values<T>(Series<T> xs){return xs.values;}";
        const string last = "T Last<T>(T[] xs,T seed,int take){var r=seed;foreach(T x in xs){if(take){r=x;}}return r;}";
        const string first = "Series<T> FirstItems<T>(Series<T> xs,int limit){var keep=Series<T>(T[]());" +
            "foreach(T item in xs.values){if(Count(keep.values)<limit){keep=Push<T>(keep,item);}}return keep;}";
        const string two = "Append(Append(int[](),n),n+3)";
        const string rows = "Append(Append(Row[](),Row(n,1)),Row(n+3,2))";
        const string shadow = "private record T{int other;}private record E{int other;}" +
            "private int keep(int v){return v;}private int item(int v){return v;}";
        int checks = 0;
        void Check(bool valid, string reason)
        {
            if (!valid) throw new Exception(reason);
            checks++;
        }

        static SourceText Source(string helper, string? main = null)
        {
            var visibility = main == null ? "public " : "private ";
            var name = main == null ? "Lists" : "App";
            return new SourceText($"namespace {name};{visibility}{series}{visibility}{push}{visibility}{values}{visibility}{helper}{main}",
                name + ".gv");
        }

        void Test(string helper, string call, int expected, int visits, string declarations = "")
        {
            var main = declarations + $"public int main(int n){{return {call};}}";
            var app = new SourceText("namespace App;import Lists;" + shadow + main, "Client.gv");
            var lib = Source(helper);
            var bytes = GiveModule.Create("Lists", [lib]).Write();
            var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Check(pin.Write().SequenceEqual(bytes), "Pin replay changed.");
            Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(Source(helper, main))));
            Scalar(pin.Link(SyntaxTree.ParseGiveText(app)));
            Package(new GivePackage([lib, app]));
            Package(new GivePackage([app], modules: [pin]));

            void Scalar(GiveBinding binding)
            {
                var analysis = binding.Plan();
                var scalar = analysis.Scalar ?? throw new Exception(helper + "\n" + string.Join("\n", analysis.Diagnostics));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
                Probe(o => ScalarRunner.RunChecked(plan, 9, default, o));
                Probe(o => ScalarRunner.Run(plan, 9, default, o));
            }

            void Package(GivePackage package)
            {
                var model = EntryPackage.Read(package.Model.Write());
                var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
                Probe(o => runner.RunChecked([9], default, o));
                Probe(o => runner.Run([9], default, o));
            }

            void Probe(Func<IterationOptions, object> run)
            {
                int seen = 0;
                var actual = run(new(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; }));
                Check(actual.Equals(expected) && seen == visits, $"{call} produced {actual} after {seen} visits.");
                if (visits == 0) return;
                try { run(new(visits - 1)); throw new Exception("Missing visit ceiling for " + call); }
                catch (IterationLimitException e) when (e.Limit == visits - 1) { checks++; }
            }
        }

        // A disabled update still visits each item. Its unused index must stay lazy.
        Test(last, $"Last<int>({two},3,1)", 12, 2);
        Test(last.Replace("r=x;", "r=x;r=seed;"), $"Last<int>({two},3,1)", 3, 2);
        Test(last.Replace("r=x;", "return x;"), $"Last<int>({two},3,1)", 9, 1);
        Test(last.Replace("r=x;", "if(take){r=x;}"), $"Last<int>({two},3,1)", 12, 2);
        Test(last.Replace("r=x;", "{var next=x;r=next;}"), $"Last<int>({two},3,0)", 3, 2);
        Test(last, "Last<int>(int[](),3,1)", 3, 0);
        Test(last.Replace("r=x;", "r=xs[99];"), $"Last<int>({two},3,0)", 3, 2);
        Test(last.Replace("r=x;}", "r=x;}else{r=xs[0];}"), $"Last<int>({two},3,0)", 9, 2);
        Test(last.Replace("int take", "bool take").Replace("r=x;}", "r=x;}else{r=xs[99];}"),
            $"Last<int>({two},3,n>0)", 12, 2);
        const string build = "T[] Gather<T>(T[] xs,int limit){T[] dst=T[]();var src=xs;foreach(var x in src)" +
            "{if(Count(dst)<limit){dst=Append(dst,x);}}return dst;}";
        Test(build, $"Count(Gather<int>({two},1))", 1, 2);
        Test(first, $"FirstItems<int>(Series<int>({two}),1).values[0]", 9, 2);
        Test(first, $"Count(FirstItems<int>(Series<int>({two}),0).values)", 0, 2);
        Test(first.Replace("xs.values", "Values<T>(xs)"), $"FirstItems<int>(Series<int>({two}),2).values[1]", 12, 2);
        Test(first.Replace("var keep", "T[] src=Values<T>(xs);var keep").Replace("in xs.values", "in src"),
            $"FirstItems<Row>(Series<Row>({rows}),1).values[0].b", 1, 2, "private record Row{int a;int b;}");

        const string batch = "Series<T> AppendMatchingBatch<T>(Series<T> seed,T[] items,int batch,int wanted){" +
            "T[] src=items;Series<T> keep=seed;foreach(T item in src){if(batch==wanted){keep=Push<T>(keep,item);}}return keep;}";
        const string add = "AppendMatchingBatch<int>(Series<int>(Append(int[](),1)),";
        Test(batch, $"{add}{two},n,9).values[2]", 12, 2);
        Test(batch, $"Count({add}{two},n,0).values)", 1, 2);
        Test(batch, $"Count({add}int[](),n,9).values)", 1, 0);

        // The array belongs to the consumer. Each element, including
        // the fallback for an empty array, keeps its Data.Row identity.
        var lists = GiveModule.Create("Lists", [Source(last)]);
        var records = GiveModule.Create("Data", [new SourceText(
            "namespace Data;public record Row{int a;int b;}public Row NewRow(int n){return Row(n,1);}", "Data.gv")]);
        var foreign = new SourceText("namespace App;import Lists;import Data;" +
            "public int main(int n){return Last<Row>(Row[](),NewRow(n),0).a;}", "Client.gv");
        foreach (bool populated in new[] { false, true })
        {
            var client = populated ? new SourceText(foreign.Text.Replace("Row[](),NewRow(n),0",
                "Append(Row[](),NewRow(42)),NewRow(n),1"), foreign.Path) : foreign;
            var model = new GivePackage([client], modules: [lists, records], entries: ["App.main"]).Model;
            var link = EntryPackage.Read(model.Write()).Link(["App.main"], [])["App.main"];
            var run = new EntryRunner(link, (_, _) => throw new Exception("Unexpected host call."));
            int expected = populated ? 42 : 3;
            Check(run.RunChecked([3]).Equals(expected) && run.Run([3]).Equals(expected),
                "Imported element changed on a guarded foreach.");
        }

        // An uncalled helper must reject a bad assignment even in a dead arm.
        void Invalid(string helper, string code = "GV2082", string? token = null)
        {
            var source = Source(helper, "public int main(int n){return n;}");
            var tree = SyntaxTree.ParseGiveText(source);
            Check(tree.Diagnostics.IsEmpty, "Invalid fixture syntax: " + helper);
            var errors = DataCompiler.BindGive(tree).Diagnostics;
            Check(errors.Any(d => d.Code == code && (token == null ||
                source.Text.Substring(d.Span.Start, d.Span.Length) == token)),
                $"Expected {code} at {token} for {helper}, got {string.Join(" ", errors)}");
            Reject(() => new GivePackage([source]));
            Reject(() => GiveModule.Create("Lists", [Source(helper)]));

            void Reject(Action bind)
            {
                try { bind(); }
                catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
                { checks++; return; }
                throw new Exception("Published invalid helper: " + helper);
            }
        }
        Invalid(last.Replace("if(take)", "if(x)"), token: "x");
        Invalid(last.Replace("if(take)", "if(xs)"), token: "xs");
        Invalid(last.Replace("if(take)", "if(later)"), token: "later");
        Invalid(last.Replace("if(take){r=x;}", "if(0){r=take;}"), token: "take");
        Invalid(last.Replace("if(take){r=x;}", "if(1){r=x;}else{r=xs;}"), token: "xs");
        Invalid(last.Replace("r=x;}", "r=x;}else{seed=x;}"), token: "seed");
        Invalid(last.Replace("r=x;", "x=r;"), token: "x");
        Invalid(last.Replace("r=x;", "r=x;r=xs;"), token: "xs");
        Invalid(last.Replace("r=x;", "return xs;"), token: "xs");
        Invalid(last.Replace("r=x;", "if(take){r=take;}"), token: "take");
        Invalid(last.Replace("r=x;", "{var next=xs;r=next;}"), token: "next");
        Invalid(last.Replace("return r;", "return seed;"));
        Invalid(last.Replace("return r;", "return if(take>0){r}else{x};"), token: "x");
        Invalid(last.Replace("T x in", "T r in"), token: "r");
        Invalid(last.Replace("T x in", "int x in"), token: "int");
        Invalid(last.Replace("var r", "int r"), token: "int");
        Invalid(last.Replace("r=x;", "r=Last<T>(xs,seed,take);"), "GV2083");
        Invalid(build.Replace("dst=Append", "src=Append"), token: "src");
        Invalid(build.Replace("var src=xs", "var src=dst"));
        Invalid(build.Replace("in src", "in dst"));
        Invalid(first.Replace("xs.values", "xs.other"), token: "other");
        Test(first.Replace("xs.values", "Values<T>(Series<T>(xs.values))"),
            $"FirstItems<int>(Series<int>({two}),2).values[1]", 12, 2);
        Test(first.Replace("xs.values", "((Values<T>(Series<T>(((xs).values)))))"),
            $"Count(FirstItems<int>(Series<int>({two}),0).values)", 0, 2);
        Invalid(first.Replace("xs.values", "Values<T>(Series<T>(keep.values))"),
            token: "Values<T>(Series<T>(keep.values))");
        Invalid(first.Replace("Push<T>(keep,item)", "Push<T>(keep,limit)"), token: "limit");
        Invalid(first.Replace("Push<T>(keep,item)", "Values<T>(keep)"));
        Invalid(first.Replace("Count(keep.values)", "Count(keep)"));
        Invalid("bool TestGuard<T>(T[] xs,bool(int) pred){var r=0<1;foreach(T x in xs){if(pred(0)){r=1<2;}}return r;}");

        Console.WriteLine($"PASS {checks} guarded generic foreach checks");
    }
}
