// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CharacterLoopChecks
{
    private static void Check(bool test, string detail)
    {
        if (!test) throw new Exception("Character iteration: " + detail);
    }

    private static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new SourceText(source, "Letters.gv"));

    private static EntryPackage Package(string source)
    {
        var bytes = new GivePackage([new(source, "Letters.gv")]).Model.Write();
        var package = EntryPackage.Read(bytes);
        Check(package.Version == EntryPackage.CharacterSchema && package.Write().SequenceEqual(bytes), "retained round trip");
        return package;
    }

    private static void Match(string body, (string Text, object Expected, int Visits)[] rows, string result = "int",
        string helpers = "")
    {
        string code = $"namespace Letters; public {result} main(string input){{{body}}} {helpers}";
        var analysis = DataCompiler.AnalyzeGive(Parse(code));
        if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
            throw new Exception(code + "\n" + string.Join("\n", analysis.Diagnostics));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
        Check(scalar.Version == ScalarPlan.CharacterSchema && scalar.Write() == analysis.Scalar.Write(), "scalar round trip");
        var entry = new EntryRunner(Package(code).Link(["Letters.main"], [])["Letters.main"], (_, _) => throw new Exception());
        foreach (var (input, expected, visits) in rows)
        foreach (bool guided in new[] { false, true })
        foreach (bool retained in new[] { false, true })
        {
            int count = 0, opened = 0, closed = 0;
            var options = new IterationOptions(visits, e =>
            {
                if (e.Phase == IterationPhase.Visit) count++;
                if (e.Phase == IterationPhase.Open) opened++;
                if (e.Phase == IterationPhase.Close) closed++;
            });
            object output;
            try
            {
                output = retained
                    ? guided ? entry.Run([input], default, options) : entry.RunChecked([input], default, options)
                    : guided ? ScalarRunner.Run(scalar, input, default, options) : ScalarRunner.RunChecked(scalar, input, default, options);
            }
            catch (Exception error) when (expected is Type) { output = error.GetType(); }
            Check(output.Equals(expected) && visits == count && opened == closed,
                $"{retained}/{guided} on {input.Length} units expected {expected} in {visits}, got {output} in {count}, {opened}/{closed}");
        }
    }

    internal static void Headers()
    {
        // A lone final assignment projects to LoopSyntax. A nested block
        // keeps RepeatSyntax. Both must diagnose the original type token.
        foreach (bool block in new[] { false, true })
        {
            string nested = block ? "{ var copy = c; }" : "";
            string Loop(string type, string input) =>
                $"namespace Letters; public int main(string s){{var sum=0; foreach(/*item*/ {type} c in {input})" +
                "{" + nested + "sum=sum+(int)c;} return sum;}";
            foreach (var (input, type, expected) in new[]
            {
                ("s", "char", 0x1f3b8 + 65),
                ("Utf8(s)", "int", 65 + 240 + 159 + 142 + 184),
                ("Utf8(s)[1..]", "int", 240 + 159 + 142 + 184)
            })
            {
                foreach (var spelling in new[] { type, "var" })
                {
                    string code = Loop(spelling, input);
                    var tree = Parse(code);
                    var nodes = tree.Root.DescendantNodes();
                    var declared = block ? nodes.OfType<RepeatSyntax>().Single().DeclaredType :
                        nodes.OfType<LoopSyntax>().Single().DeclaredType;
                    Check(tree.ToFullString() == code && declared?.Text == (spelling == "var" ? null : type), code);
                    var scalar = DataCompiler.AnalyzeGive(tree);
                    if (scalar.Scalar == null) throw new Exception(code + "\n" + string.Join("\n", scalar.Diagnostics));
                    var entry = new GivePackage([tree.SourceText]).Model.Link(["Letters.main"], [])["Letters.main"];
                    var runner = new EntryRunner(entry, (_, _) => throw new Exception());
                    const string sample = "A🎸";
                    Check(ScalarRunner.Run(scalar.Scalar, sample).Equals(expected) &&
                        ScalarRunner.RunChecked(scalar.Scalar, sample).Equals(expected) &&
                        runner.Run([sample]).Equals(expected) && runner.RunChecked([sample]).Equals(expected), code);
                }
                RejectHeader(Loop(type == "char" ? "int" : "char", input));
            }
        }
        RejectHeader("int main(string s){var r=0; if(false){foreach(/*item*/ int c in s){r=r+1;}} return r;}");
        RejectHeader("record Row{int n;} int main(string s){var r=Row(0);" +
            "foreach(/*item*/ int c in s){r=Row(r.n+1);}return r.n;}");
        const string count = "int main(int n){var r=0;for(TYPE i=0;i<n;i++){r=r+i;}return r;}";
        foreach (string type in new[] { "int", "var" })
            Check(DataCompiler.AnalyzeGive(Parse(count.Replace("TYPE", type))).Scalar is { } plan &&
                ScalarRunner.Run(plan, 5).Equals(10), type);
        Check(Parse(count.Replace("TYPE", "char")).Diagnostics.Any(d => d.Code == "GV2033"), "char counter");
        LegacyHeaders();
        Console.WriteLine("PASS explicit foreach types, loop projections, lexical diagnostics and old module pins");
    }

    private static void RejectHeader(string code)
    {
        var analysis = DataCompiler.AnalyzeGive(Parse(code));
        int start = code.IndexOf("/*item*/ ", StringComparison.Ordinal) + "/*item*/ ".Length;
        int length = code.IndexOf(' ', start) - start;
        Check(analysis.Scalar == null && analysis.Diagnostics.Any(d => d.Code == "GV2034" &&
            d.Span == new TextSpan(start, length)), code + "\n" + string.Join("\n", analysis.Diagnostics));
    }

    private static void LegacyHeaders()
    {
        // Captured with b100aeb. The old parser discarded "int" on text.
        // Rebind only pinned bodies under those semantics, never fresh callers.
        const string scoped = """{"schema":"give.module.v7","name":"Legacy","sources":["namespace Legacy; public char Last(string s){var r=\u0027?\u0027; foreach(int c in s){r=c;} return r;}"],"types":[],"exports":[{"name":"Last","result":"char","constant":false,"parameters":[{"name":"s","type":"text"}]}]}""";
        const string flat = """{"schema":"give.module.v20","name":"Legacy","types":[],"exports":[{"name":"Last","parameters":[{"name":"s","type":"text"}],"result":"char"}],"source":"char Last(string s){char r=\u0027?\u0027; foreach(int c in s){{ var unused = c; }r=c;} return r;}","contracts":{"receivers":[],"functions":[]}}""";
        foreach (var (archive, pin, header) in new[]
        {
            (scoped, "4631feecc4e7698421b15b028077c28481a0302d6f0147d68e4b5fa063870b4c", "namespace Client; import Legacy; public "),
            (flat, "f183e437f90e3bf90fd2d6b1af3d044583e91b17a95d5a1f07f2819d9fcc6dcc", "")
        })
        {
            var bytes = Encoding.UTF8.GetBytes(archive);
            var module = GiveModule.Read(bytes, pin);
            Check(module.Write().SequenceEqual(bytes), "changed legacy pin");
            try
            {
                GiveModule.Read(bytes, new string('0', 64));
                throw new Exception("Accepted unverified source");
            }
            catch (InvalidDataException e) when (e.Message.Contains("pin", StringComparison.Ordinal)) { }
            var app = Parse(header + "char main(string s){return Last(s);}");
            var binding = module.Link(app).Plan();
            var result = new Rune(0x1f3b8);
            Check(binding.Scalar is { } plan && ScalarRunner.Run(plan, "A🎸").Equals(result), "relocated module");
            var invalid = Parse(header + "char main(string s){var r=Last(s);foreach(int c in s){r=c;}return r;}");
            Check(module.Link(invalid).Diagnostics.Any(d => d.Code == "GV2034"), "legacy grammar leaked to caller");
            if (header.Length == 0) continue;
            try
            {
                _ = new GivePackage([invalid.SourceText], modules: [module]);
                throw new Exception("Legacy grammar leaked to package caller");
            }
            catch (InvalidDataException e) when (e.Message.Contains("GV2034", StringComparison.Ordinal)) { }
            var package = new GivePackage([app.SourceText], modules: [module]).Model;
            var entry = package.Link(["Client.main"], [])["Client.main"];
            Check(new EntryRunner(entry, (_, _) => throw new Exception()).RunChecked(["A🎸"]).Equals(result),
                "pinned package");
        }
        try
        {
            GiveModule.Create("Legacy", Parse("namespace Legacy; public char Last(string s){" +
                "var r='?'; foreach(int c in s){r=c;} return r;}"));
            throw new Exception("Fresh pack accepted mismatched foreach annotation");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2034", StringComparison.Ordinal)) { }
    }

    public static void Run()
    {
        Headers();
        Match("""return input == "é" || input != ("e" + "́") && input == "🎸";""",
            [("",false,0), ("é",true,0), ("e\u0301",false,0), ("🎸",true,0), ("🎸\0",false,0)], "bool");
        Match("""return input != Copy(input);""", [("",false,0), ("\0a🎸",false,0), ("e\u0301",false,0)],
            "bool", """private string Copy(string s){return ""+s;}""");
        Match("""return input == "A" && Gate;""", [("A",true,0), ("a",false,0)],
            "bool", """private const bool Gate = "x" != "X" && "🎸" == "\ud83c\udfb8";""");
        foreach (string source in new[] { "input", "(input)", "Copy(input)", "Box(input,1/0).name", "input+\"\"" })
        {
            Match($$"""
                var sum = 0;
                foreach (var letter in {{source}}) {
                    if (letter == '!') { break; }
                    if (letter == '?') { continue; }
                    sum = sum + (int)letter;
                }
                return sum;
                """, [("",0,0), ("A🎸!x",127993,3), ("e\u0301",870,2), ("é",233,1),
                    ("\0?B",66,3), ("!"+new string('x',65_537),0,1)],
                helpers: """private string Copy(string s){return s;} record Box { string name; int ignored; }""");
        }
        Match("""
            var n = 0;
            foreach (var letter in input) { n = n + 1; }
            return n;
            """, [("🎸"+new string('a',65_536),65_537,65_537)]);
        Match("""
            var total = 0;
            var count = 0;
            foreach (var c in input) {
                if (c == '!') { return total + count; }
                var plus = (int n) => n + (int)c;
                for (var i = 0; i < 2; i++) {
                    total = plus(total);
                    count = count + 1;
                }
            }
            return total;
            """, [("",0,0), ("A🎸!x",255990,7), ("A",130,3), ("!",0,1)]);
        Match("""
            var count = 0;
            foreach (var c in input) { count = count + (1 / ((int)c - 65)); }
            return count;
            """, [("",0,0), ("B",1,1), ("BA",typeof(DivideByZeroException),2)]);
        LinkedStages();
        NestedQuota();
        Effects();
        foreach (string value in new[] { "input == 'x'", "input != 1", "input < input", "input == true" })
        {
            string source = $"bool main(string input){{return {value};}}";
            var result = DataCompiler.AnalyzeGive(Parse(source));
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == "MS5108"), "rejected " + value);
        }
        Console.WriteLine("PASS ordinal string equality, Unicode scalar foreach, captures, exact visits, lazy exits and checked/retained effects");
    }

    private static void LinkedStages()
    {
        var stage = DataCompiler.AnalyzeGive(Parse("""
            string main(string s) {
                var outText = "";
                foreach (var c in s) {
                    if (c == '!') { break; }
                    outText = outText + $"{c}";
                }
                return outText;
            }
            """)).Scalar!;
        var composition = ScalarComposition.Create([new("Letters.Stage",stage)],
            [new("Letters.Twice",["Letters.Stage","Letters.Stage"])]);
        string saved = composition.Write();
        var loaded = ScalarComposition.Read(Encoding.UTF8.GetBytes(saved));
        Check(loaded.Version == ScalarComposition.CharacterSchema && loaded.Write() == saved, "linked round trip");
        try
        {
            ScalarComposition.Read(Encoding.UTF8.GetBytes(saved.Replace(
                ScalarComposition.CharacterSchema, ScalarComposition.PrimitiveSchema)));
            throw new Exception("Accepted a downgraded character composition");
        }
        catch (InvalidDataException) { }
        foreach (bool guided in new[] { false, true })
        {
            object Run(int max) => guided
                ? CompositionRunner.Run(loaded, "Letters.Twice", "A🎸!x", default, new(max))
                : CompositionRunner.RunChecked(loaded, "Letters.Twice", "A🎸!x", default, new(max));
            Check(Run(5).Equals("A🎸"), "character result through second stage");
            try { Run(4); throw new Exception("Missed shared quota"); }
            catch (IterationLimitException) { }
        }
    }

    private static void NestedQuota()
    {
        const string code = """
            namespace Letters;
            public int main(string s) {
                var n = 0;
                foreach (var c in s) {
                    if (c == '!') { return n; }
                    for (var i = 0; i < 2; i++) { n = n + (int)c; }
                }
                return n;
            }
            """;
        var scalar = DataCompiler.AnalyzeGive(Parse(code)).Scalar!;
        var runner = new EntryRunner(Package(code).Link(["Letters.main"], [])["Letters.main"], (_, _) => throw new Exception());
        foreach (bool guided in new[] { false, true })
        foreach (bool retained in new[] { false, true })
        {
            var closes = new List<(int, int)>();
            var controls = new IterationOptions(6, e => {
                if (e.Phase == IterationPhase.Close) closes.Add((e.Count, e.Visits));
            });
            const string input = "A🎸!x";
            try
            {
                _ = retained
                    ? guided ? runner.Run([input], default, controls) : runner.RunChecked([input], default, controls)
                    : guided ? ScalarRunner.Run(scalar, input, default, controls) : ScalarRunner.RunChecked(scalar, input, default, controls);
                throw new Exception("Missed quota");
            }
            catch (IterationLimitException) { }
            // Each typed cell can remain lazy after an early outer return.
            Check(closes.SequenceEqual([(-1,3),(2,2),(2,1)]),
                $"nested prefix {guided}/{retained}: {string.Join(",", closes)}");
        }
    }

    private static void Effects()
    {
        const string code = """
            namespace Letters;
            read string Load();
            ordered log int Write(int n);
            public int main() {
                var total = 0;
                foreach (var c in Load()) {
                    if (c == '!') { break; }
                    var seen = Write((int)c);
                    total = total + 1;
                }
                return total;
            }
            """;
        var route = Package(code).Link(["Letters.main"], [
            new HostBinding(new("host.Letters.Load", [], "text", Effect.Read)),
            new HostBinding(new("host.Letters.Write", ["int"], "int", Effect.Ordered, "log"), "log")
        ])["Letters.main"];
        foreach (bool guided in new[] { false, true })
        foreach (var (data, limit, expected, visits, writes) in new (string,int,object,int,int[])[] {
            ("",0,0,0,[]), ("!",1,0,1,[]), ("A🎸!Q",3,2,3,[65,127928]),
            ("A🎸Q",2,typeof(IterationLimitException),2,[65,127928]),
            ("ABC",3,typeof(OperationCanceledException),2,[65,66]),
            ("AZQ",3,typeof(IOException),2,[65,90])
        })
        {
            using var stop = new CancellationTokenSource();
            int loads = 0;
            var calls = new List<int>();
            var trace = new List<IterationEvent>();
            var runner = new EntryRunner(route, (binding, args) => {
                if (binding.Contract.Name == "host.Letters.Load") { loads++; return data; }
                var point = (int)args[0];
                calls.Add(point);
                if (point == 'B') stop.Cancel();
                if (point == 'Z') throw new IOException();
                return point;
            });
            var options = new IterationOptions(limit, trace.Add);
            object result;
            try { result = guided ? runner.Run([], stop.Token, options) : runner.RunChecked([], stop.Token, options); }
            catch (Exception ex) when (expected is Type) { result = ex.GetType(); }
            Check(result.Equals(expected) && loads == 1 && calls.SequenceEqual(writes) && trace.Count == visits + 2 &&
                trace.All(e => !e.HasKnownCount && e.Count == -1) &&
                trace[0].Phase == IterationPhase.Open && trace[^1].Phase == IterationPhase.Close && trace[^1].Visits == visits,
                $"{guided} {data} {result}, {loads} reads, {trace.Count} events, writes {string.Join(",", calls)}");
        }
    }
}
