// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ArrayEachChecks
{
    private const string Entry = "Study.main";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string context)
        {
            if (!ok) throw new Exception(context);
            checks++;
        }

        // Both readers must execute an ordinary counted step. Check the visit
        // limit independently, including attempts that stop before the tail.
        void Test(string source, int expected, int visits, string? item = null, bool quota = false,
            string? scalarHash = null, string? packageHash = null, bool array = true)
        {
            var file = new SourceText("namespace Study; " + source, "Study.gv");
            var tree = SyntaxTree.ParseGiveText(file);
            var binding = DataCompiler.BindGive(tree);
            var result = binding.Plan();
            if (result.Scalar is not { } plan) throw new Exception(source + "\n" + string.Join(" ", result.Diagnostics));
            var build = new GivePackage([file], entries: [Entry]);
            var payload = build.Model.Write();
            var bytes = Encoding.UTF8.GetBytes(plan.Write());
            var scalar = ScalarPlan.Read(bytes);
            var model = EntryPackage.Read(payload);
            if (scalarHash != null)
                Check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == scalarHash &&
                      Convert.ToHexStringLower(SHA256.HashData(payload)) == packageHash, "Changed legacy bytes: " + source);
            if (item != null)
            {
                var loop = tree.Root.DescendantNodes().OfType<StatementSyntax>().First(s =>
                    s is LoopSyntax { Keyword.Text: "foreach" } or RepeatSyntax { Keyword.Text: "foreach" });
                var keyword = loop is RepeatSyntax repeat ? repeat.Keyword : ((LoopSyntax)loop).Keyword;
                string? sequenceType = array ? item + "[]" : null;
                Check(build.LocalTypeAt(file.Path, loop.Name.Span) == item && binding.LocalTypes[loop.Name.Span] == item,
                    "Wrong item type: " + source);
                Check(build.LocalTypeAt(file.Path, keyword.Span) == sequenceType &&
                      binding.LocalTypes.GetValueOrDefault(keyword.Span) == sequenceType, "Wrong sequence type: " + source);
            }
            var runner = new EntryRunner(model.Link([Entry], [])[Entry], (_, _) => throw new Exception("Unexpected host"));
            foreach (bool retained in new[] { false, true })
            foreach (bool guided in new[] { false, true })
            {
                void Execute(int limit, object answer)
                {
                    int seen = 0;
                    var options = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                    object value;
                    try
                    {
                        value = retained
                            ? guided ? runner.Run([0], default, options) : runner.RunChecked([0], default, options)
                            : guided ? ScalarRunner.Run(scalar, 0, default, options) : ScalarRunner.RunChecked(scalar, 0, default, options);
                    }
                    catch (IterationLimitException e) when (e.Limit == limit) { value = typeof(IterationLimitException); }
                    Check(value.Equals(answer) && seen == limit,
                        $"retained={retained} guided={guided} got {value}/{seen}, expected {answer}/{limit}: {source}");
                }
                Execute(visits, expected);
                if (quota) Execute(visits - 1, typeof(IterationLimitException));
            }
        }

        // A saved alias is essential in the counted oracle when the body
        // changes xs. The bound and every read refer to the original value.
        void Compare(string type, string init, string body, int expected, int visits, string extra = "",
            string before = "", string after = "sum", string sequence = "xs", bool quota = false)
        {
            string prefix = extra + " public int main(int n){var xs=" + init + ";var sum=0;" + before;
            string suffix = body + "}return " + after + ";}";
            Test(prefix + "var frozen=" + sequence + ";for(int i=0;i<Count(frozen);i++){var x=frozen[i];" +
                 suffix, expected, visits, quota: quota);
            foreach (string header in new[] { "var", type })
                Test(prefix + $"foreach({header} x in {sequence}){{" + suffix, expected, visits, type, quota);
        }

        const string ints = "Append(Append(Append(int[](),257),-3),9)";
        const string chars = "Append(Append(char[](),'A'),'🌈')";
        const string row = "private record Row{int key;int fee;}";
        const string rows = "Append(Append(Row[](),Row(17,2)),Row(8,4))";
        Compare("int", ints, "sum=sum+x;", 263, 3);
        Compare("char", chars, "sum=sum+(int)x;", 127817, 2);
        Compare("Row", rows, "sum=sum+x.key*x.fee;", 66, 2, row);
        Compare("int", "int[]()", "sum=sum+1/n;", 0, 0);
        Compare("int", ints, "if(x==257){continue;}if(x==9){break;}sum=sum+x;", -3, 3);
        Compare("int", ints, "if(x<0){return x;}sum=sum+248/(x-9);", -3, 2, quota: true);
        Compare("char", chars, "if(x=='A'){continue;}sum=sum+(int)x;k=k+1;", 127753, 2,
            before: "var k=0;", after: "sum+k");
        Compare("Row", rows, "sum=sum+x.key;if(x.key<9){break;}k=k+x.fee;", 27, 2, row, "var k=0;", "sum+k");
        Compare("Row", "Append(Row[](),Row(17,1/n))", "sum=sum+x.key;", 17, 1, row);
        Compare("Row", rows, "xs=ReplaceAt(xs,1,Row(100,2));sum=sum+x.key;", 133, 2, row,
            "var old=xs;", "sum+old[1].key+xs[1].key");
        Compare("int", ints, "xs=Append(xs,x);", 6, 3, after: "Count(xs)");
        Compare("int", ints, "xs=ReplaceAt(xs,2,77);sum=sum+x;", 2630977, 3,
            before: "var old=xs;", after: "sum*10000+old[2]*100+xs[2]");

        // Two visits build the source, three consume it. A repeated source
        // evaluation would exceed the exact same request-wide quota.
        const string pass = "private int[] Pass(int[] a){var t=0;for(var z=0;z<2;z++){t=t+1;}" +
                            "return if(t==2){a}else{int[]()};}";
        Compare("int", ints, "sum=sum+x;", 263, 5, pass, sequence: "Pass(xs)", quota: true);
        Compare("int", ints, "sum=sum+x;k=k+1;", 266, 5, pass, "var k=0;", "sum+k", "Pass(xs)", true);
        Test("public int main(int n){var a=Append(Append(int[](),1),2);var z=0;" +
            "foreach(int x in a){foreach(var y in a){z=z+x*y;}}return z;}", 9, 6, quota: true);
        Test("public int main(int n){var xs=Append(int[](),1/n);var z=0;if(n>0){foreach(int x in xs){z=z+x;}}return z;}", 0, 0);
        Test("private T[] Pair<T>(T a,T b){return Append(Append(T[](),a),b);}" +
            "public int main(int n){var z=0;foreach(int x in Pair<int>(7,8)){z=z+x;}return z;}", 15, 2);
        Test("private record Basket<T>{T[] items;}public int main(int n){var b=Basket<int>(Append(int[](),8));" +
            "var z=0;foreach(var x in b.items){z=z+x;}return z;}", 8, 1);
        Test("private int Total(int[] a){var z=0;foreach(int x in a){z=z+x;}return z;}" +
            "private const int Saved=Total(Append(int[](),257));public int main(int n){return Saved;}", 257, 0);
        Test("public int main(int n){var z=0;foreach(string s in Append(string[](),\"ABC\")){z=z+Length(s);}return z;}",
            3, 1, "text");
        foreach (var name in new[] { "char", "byte", "string" })
            Test($"private record {name}{{int value;}}public int main(int n){{var z=0;" +
                $"foreach({name} x in Append({name}[](),{name}(7))){{z=z+x.value;}}return z;}}", 7, 1, name);

        // Pin an old mixed program. Merely containing an array must not
        // change the meaning or encoded form of a byte traversal.
        const string mixed = "public int main(int n){var xs=int[]();foreach(int x in Byte(255)){xs=Append(xs,x);}return xs[0];}";
        Test(mixed, 255, 1, "int", scalarHash: "16b2ac692fe7d897ec0077a84fd387bd81413adf63951e85c4af4ec8a091457f",
            packageHash: "354ad8aef425bcd198a362cd7f7a89077496793a23f73722b33dd230c2cca1f1", array: false);
        Test("private int Hidden(){var a=int[]();var z=0;foreach(int x in a){z=z+x;}return z;}" + mixed, 255, 1, "int");
        Test("public int main(int n){var b=Utf8(\"AB\");var z=0;foreach(var x in b[..]){z=z+x;}return z;}", 131, 2, "int", array: false);
        Test("public int main(int n){var z=0;foreach(char x in \"A🌈\"){z=z+(int)x;}return z;}", 127817, 2, "char", array: false);

        void Invalid(string template, string expected = "GV2034", string? packageCode = null)
        {
            var source = new SourceText("namespace Study; " + template, "Study.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == expected), template);
            try { _ = new GivePackage([source]); }
            catch (InvalidDataException e) when (e.Message.Contains(packageCode ?? expected, StringComparison.Ordinal)) { checks++; return; }
            throw new Exception("Accepted invalid package: " + template);
        }
        foreach (var (type, input) in new[] { ("int", chars), ("char", ints), ("long", ints),
                     ("Other", rows), ("Row", ints), ("int", rows) })
        {
            string source = "namespace Study; " + row + " private record Other{int key;int fee;}" +
                $"public int main(int n){{var z=0;foreach({type} x in {input}){{z=z+1;}}return z;}}";
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Study.gv")));
            int start = source.IndexOf("foreach(", StringComparison.Ordinal) + "foreach(".Length;
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == "GV2034" &&
                d.Span == new TextSpan(start, type.Length)), "Wrong annotation anchor: " + source);
        }
        Invalid("public int main(int n){var xs=int[]();for(int i=0;i<Count(xs);i++){xs=Append(xs,i);}return n;}");
        Invalid("public int main(int n){var z=0;foreach(var x in int[]()){x=0;z=z+x;}return z;}", "GV2043");
        Invalid("public int main(int n){var z=0;foreach(var x in int[]()){z=z+x;}return x;}", "MS5105");
        Invalid("public int main(int n){var z=0;foreach(char x in Byte(1)){z=z+1;}return z;}");
        Invalid("public int main(int n){var z=0;foreach(int x in \"a\"){z=z+1;}return z;}");
        Invalid(row + "public int main(int n){var z=0;foreach(var x in Row(1,2)){z=z+1;}return z;}");

        // A bad header cannot make previously checked array or record
        // layouts unwritable. Independent assignment errors must survive.
        const string costs = """
            namespace Costs;
            private record Rate { int cents; }
            private record Other { int cents; }
            public int main(int n){
                var rows=Append(Rate[](),Rate(n));
                var total=0;
                foreach(Other row in rows){rows=ReplaceAt(rows,0,Rate(0));total+=row.cents;}
                return total;
            }
            """;
        void Diagnostics(string code, params (string Code, string Token)[] expected)
        {
            var file = new SourceText(code, "Costs.gv");
            var binding = DataCompiler.BindGive(SyntaxTree.ParseGiveText(file));
            var actual = binding.Diagnostics.Select(d => (d.Code, code.Substring(d.Span.Start, d.Span.Length)));
            Check(actual.SequenceEqual(expected), $"{code}\n{string.Join(", ", actual)}");
        }
        Diagnostics(costs, ("GV2034", "Other"));
        Diagnostics(costs.Replace("total+=row.cents;", ""), ("GV2034", "Other"));
        Diagnostics(costs.Replace("total+=row.cents;", "n=3;"), ("GV2034", "Other"), ("GV2035", "n"));
        Diagnostics(costs.Replace("total+=row.cents;", "total+=missing;"), ("GV2034", "Other"), ("MS5105", "missing"));
        const string replace = "rows=ReplaceAt(rows,0,Rate(0));";
        string valid = costs.Replace("Other row", "Rate row");
        Diagnostics(valid);
        Diagnostics(valid.Replace("var total=0;", "var prior=missing;var total=0;")
            .Replace(replace, "rows=rows;"), ("MS5105", "missing"));
        Diagnostics(costs.Replace("var total=0;", "var price=Rate(0);var total=0;")
            .Replace(replace, "price=Rate(1);"), ("GV2034", "Other"));
        Diagnostics(valid.Replace(replace, "n=1;"), ("GV2035", "n"));
        Diagnostics(valid.Replace("var total=0;", "var opt=Optional(true,n);var total=0;")
            .Replace(replace, "opt=Optional(true,n);"), ("GV2035", "opt"));

        // Invalid layouts can still have placeholder widths during recovery.
        foreach (var field in new[] { "Bad", "Missing" })
            Invalid($"private record Bad{{{field} member;}}" +
                "private int Walk(Bad b){var state=b;for(var i=0;i<1;i++){state=b;}return 1;}" +
                "public int main(int n){return n;}", "GV2004", field == "Missing" ? "GV4004" : "GV2004");
        Console.WriteLine($"PASS {checks} owned array foreach checks");
    }
}
