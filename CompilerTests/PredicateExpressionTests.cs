// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Predicate operands are ordinary computations. Only the selected arm can run.</summary>
internal static class PredicateExpressionTests
{
    public static void Test()
    {
        int schedules = Observations();
        NestedReturns();
        Permissions();
        Library();
        Errors();
        Console.WriteLine($"PASS computed conditions, {schedules} schedules, guards, permissions and diagnostics");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException($"Predicate: {reason}");
    }

    private static EmitResult Flow(string source)
    {
        var tree = SyntaxTree.ParseText(source);
        var result = new Compilation(tree).Emit();
        Require(result.Success && tree.ToFullString() == source, string.Join(", ", result.Diagnostics));
        Verifier.Verify(result.Graph!);
        return result;
    }

    private static string Slice(string source, TextSpan span) => source[span.Start..span.End];

    private static int Observations()
    {
        const string code = """
            int main(){var __expr0=3;if(Score(__expr0) /* 🍃 */ < Threshold(__expr0)){
                return write(output.yes,__expr0);}else{return write(output.no,__expr0);}}
            int Score(int n){return read(input.score);}
            int Threshold(int n){return read(input.threshold);}
            """;
        var tree = SyntaxTree.ParseText(code);
        int offset = code.IndexOf("Threshold(", StringComparison.Ordinal);
        Require(tree.FindNode(offset) is InvocationSyntax call && Slice(code, call.Span) == "Threshold(__expr0)" &&
            SemanticModel.Create(tree).GetSymbolInfo(offset)?.Definition.Start == code.LastIndexOf("Threshold", StringComparison.Ordinal),
            "right operand navigation or definition");
        var result = Flow(code);
        var graph = result.Graph!;
        var reads = graph.Nodes.Where(n => n.Op == "read").ToArray();
        var less = graph.Nodes.Single(n => n.Op == "less");
        Require(reads.Length == 2 && less.Inputs.SequenceEqual(reads.Select(r => r.Id)) &&
            reads.Select(r => Slice(code, result.Origins[r.Id].CallSites.Single())).SequenceEqual(["Score", "Threshold"]) &&
            Slice(code, result.Origins[less.Id].Span) == "Score(__expr0) /* 🍃 */ < Threshold(__expr0)" &&
            graph.Nodes.Where(n => n.Op == "write").All(n => n.Guards is [var g] && g.Id == less.Id),
            "comparison occurrence, call-site spans or guards");
        int schedules = 0;
        foreach (var faults in new string[][] { [], [reads[0].Id], [reads[1].Id] })
        {
            var expected = Reference.Evaluate(result.Source!, faults);
            Require(expected.Effects.Count(e => e.Op == "read") == 2 && (faults.Length == 0
                ? expected.Values["result"] == 3 && expected.World.Count == 1 && expected.World["no"] == 3
                : expected.Failures.Length == 1 && expected.Effects.Length == 2 && expected.Values.Count == 0),
                "unexpected predicate effects");
            bool complete = Simulator.Visit(graph, faults, 10_000, run =>
            {
                Require(Compare.Equal(expected, run.Observation), "schedule-dependent predicate observation");
                schedules++;
                return true;
            });
            Require(complete, "predicate exploration truncated");
        }
        return schedules;
    }

    private static void NestedReturns()
    {
        const string template = """
            int main(){
                var __choice=INPUT;
                if(__choice<2){
                    var local=__choice;
                    if(local<1){var low=3;return write(output.log,low);}
                    else{return write(output.log,local);}
                }else if(__choice<3){return write(output.log,4);}
                else{return write(output.log,5);}
            }
            """;
        foreach (var (input, expected) in new[] { (0,3), (1,1), (2,4), (3,5) })
        {
            var code = template.Replace("INPUT", input.ToString());
            var tree = SyntaxTree.ParseText(code);
            int local = code.LastIndexOf("local", StringComparison.Ordinal);
            var index = EditorModel.Create(tree);
            Require(index.GetSymbolInfo(local)?.Definition.Start == code.IndexOf("local", StringComparison.Ordinal) &&
                !index.GetVisibleSymbols(local).Any(s => s.Name == "low") &&
                !index.GetVisibleSymbols(code.LastIndexOf("write", StringComparison.Ordinal)).Any(s => s.Name == "local"),
                "nested lexical scope");
            var program = Flow(code);
            var result = Simulator.Execute(program.Graph!, []).Observation;
            Require(result.World["log"] == expected && result.Effects.Length == 1 &&
                Compare.Equal(Reference.Evaluate(program.Source!, []), result), "nested branch effect");
        }

        const string escaped = "int main(){if(1){if(0){var inner=1;return inner;}else{return inner;}}else{return 2;}}";
        var bad = new Compilation(SyntaxTree.ParseText(escaped)).Emit();
        Require(bad.Graph == null && bad.Diagnostics.Any(d => d.Code == "MS3023" &&
            d.Span.Start == escaped.LastIndexOf("inner", StringComparison.Ordinal)), "sibling visibility");

        const string broken = "int Bad(int n){if(n){return 1;}else if(n){return 2;}}int Next(){return 3;}";
        var recovered = SyntaxTree.ParseText(broken);
        Require(!recovered.Diagnostics.IsEmpty && recovered.Root.Functions[^1].Name.Text == "Next" &&
            recovered.ToFullString() == broken, "incomplete else-if recovery");
    }

    private static void Permissions()
    {
        var named = Flow("""
            serial int main(){var n=1;if emit(Id(n)+1<3){var a=write(output.log,n);}else{var b=fail();}
                if again(Id(n)-1){var c=fail();}return n;}
            int Id(int n){return n;}
            """);
        var observation = Simulator.Execute(named.Graph!, []).Observation;
        Require(observation.Values["result"] == 1 && observation.Effects is [{ Resource: "log" }] &&
            observation.Failures.Length == 0, "named condition or hidden name reuse");

        var serial = Flow("""
            serial int main(){var ok=check(1);if(read(input.a)<read(input.b)){return 2;}else{return 3;}}
            """);
        var reads = serial.Graph!.Nodes.Where(n => n.Op == "read").ToArray();
        var gate = serial.Graph.Nodes.Single(n => n.Op == "check").Id;
        Require(reads.Length == 2 && reads.All(r => r.Success.Contains(gate)) &&
            Simulator.Execute(serial.Graph, []).Trace.Any(f => reads.All(r => f.Eligible.Contains(r.Id))),
            "predicate operands separated by a serial barrier");

        var blocked = Flow("serial int main(){var stop=fail();if(read(input.a)+1){return 1;}else{return 2;}}");
        var failure = Simulator.Execute(blocked.Graph!, []).Observation;
        Require(failure.Effects.Length == 0 && failure.Values.Count == 0 && failure.Failures.Length == 1,
            "predicate bypassed failed predecessor");
    }

    private static void Library()
    {
        const string source = """
            int First(int a,int b){return a;}
            int Pick(int n){if(First(n,Fetch(n))){return Save(n);}else{return 0;}}
            """;
        foreach (bool serial in new[] { false, true })
        {
            string code = serial ? source.Replace("int Pick", "serial int Pick") : source;
            var library = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(code), ["Pick"],
                [new("Fetch", TextKind.Int, TextKind.Int, ClrEffect.Read),
                 new("Save", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "db" }]);
            var export = library.Functions.Single();
            var plan = LibraryPlanning.Create(export);
            var read = export.Graph.Nodes.Single(n => n.Resource == "Fetch");
            var save = export.Graph.Nodes.Single(n => n.Resource == "Save");
            Require(save.After.Contains(read.Id) == serial && save.Guards.Length == 1 &&
                !plan.Roots.Contains(read.Id) && plan.Roots.Contains(save.Id) && read.Guards.IsEmpty,
                "deferred read became a root or serial completion was lost");
        }

        const string data = "text main(text s){if(Length(s)+1<ParseInt(ReadText(input.limit))){return Trim(s);}else{return s;}}";
        var graph = DataCompiler.Analyze(SyntaxTree.ParseText(data)).Graph!;
        DataVerifier.Verify(graph);
        var less = graph.Nodes.Single(n => n.Op == "Less");
        Require(graph.Nodes.Count(n => n.Op == "ReadText") == 1 &&
            graph.Nodes.Single(n => n.Op == "Trim").Guards.SequenceEqual([less.Id]) &&
            graph.Nodes.Single(n => n.Op == "Select").Inputs[0] == less.Id, "data predicate duplicated");
    }

    private static void Errors()
    {
        foreach (var condition in new[] { "n < n < n", "F(n) +", "n <", "n == == 1", "F(n)(1)" })
        {
            string text = $"int main(){{var n=1;if({condition}){{return 1;}}else{{return 2;}}}}int Next(){{return 0;}}";
            var tree = SyntaxTree.ParseText(text);
            Require(!tree.Diagnostics.IsEmpty && tree.Root.Functions[^1].Name.Text == "Next" &&
                tree.ToFullString() == text && new Compilation(tree).Emit().Graph == null, condition);
        }
        foreach (var (condition, code) in new[] { ("Key(1)", "MS3040"), ("0<Key(1)", "MS3040"),
            ("Missing(1)+2", "MS3011"), ("1<2147483648", "MS3016"), ("1<Loop()", "MS3015") })
        {
            var tree = SyntaxTree.ParseText($"type Key(int);int main(){{return 1;}}int Loop(){{if({condition}){{return 1;}}else{{return 2;}}}}");
            var result = new Compilation(tree).Emit();
            Require(result.Graph == null && result.Diagnostics.Any(d => d.Code == code) &&
                result.Diagnostics.SequenceEqual(SemanticModel.Create(tree).Diagnostics), condition);
        }
        foreach (bool left in new[] { true, false })
        foreach (int count in new[] { 64, 65 })
        {
            string operand = "1" + string.Concat(Enumerable.Repeat("+1", count));
            string predicate = left ? operand + "<2" : "1<" + operand;
            var tree = SyntaxTree.ParseText($"int F(){{if({predicate}){{return 1;}}else{{return 0;}}}}int Next(){{return 0;}}");
            Require(tree.Diagnostics.IsEmpty &&
                tree.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Count() == count &&
                tree.Root.Functions[^1].Name.Text == "Next", "condition operand count or recovery");
        }
        var forbidden = SyntaxTree.ParseText("int F(){if(Length(ReadText(input.a))){return 1;}else{return 0;}}");
        Require(DataCompiler.AnalyzeLibrary(forbidden, ["F"]).Diagnostics is [{ Code: "MS5200" }],
            "predicate masked a forbidden host read");
        var legacy = SyntaxTree.ParseText("fn main(){let x=1;if test(x+1){}return{result=x};}");
        Require(!legacy.Diagnostics.IsEmpty, "legacy named condition grammar changed");
    }
}
