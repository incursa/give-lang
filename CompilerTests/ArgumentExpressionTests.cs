// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Argument computations share the consuming statement's permission scope.</summary>
internal static class ArgumentExpressionTests
{
    public static void Test()
    {
        FlowArguments();
        ComposedCalls();
        CompositionLimits();
        DataArguments();
        InvalidArguments();
        Console.WriteLine("PASS typed calls in arithmetic, arguments, spans, permissions, ordered callbacks and bounds");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException($"Argument expressions: {reason}");
    }

    private static string Slice(string source, TextSpan span) => source[span.Start..span.End];

    private static EmitResult Flow(string source)
    {
        var tree = SyntaxTree.ParseText(source);
        var result = new Compilation(tree).Emit();
        Require(result.Success && tree.ToFullString() == source, string.Join(", ", result.Diagnostics));
        Verifier.Verify(result.Graph!);
        return result;
    }

    private static void FlowArguments()
    {
        const string source = """
            /* 🍃 */ int main(){var __expr0=3;return Twice(Send(__expr0*2 + -1) + 1);}
            int Twice(int n){return n+n;}
            int Send(int n){return write(output.log,n);}
            """;
        var tree = SyntaxTree.ParseText(source);
        int offset = source.IndexOf("Send(", StringComparison.Ordinal);
        var symbol = SemanticModel.Create(tree).GetSymbolInfo(offset);
        Require(tree.FindNode(offset) is InvocationSyntax call && Slice(source, call.Span) == "Send(__expr0*2 + -1)" &&
            symbol is { Kind: SymbolKind.Function } && symbol.Definition.Start == source.LastIndexOf("Send", StringComparison.Ordinal),
            "lost nested invocation or definition");
        var result = Flow(source);
        var write = result.Graph!.Nodes.Single(n => n.Op == "write");
        Require(result.Origins[write.Id].CallSites is [var site] && Slice(source, site) == "Send",
            "wrong nested origin");
        foreach (var faults in new string[][] { [], [write.Id] })
        {
            var observed = Simulator.Execute(result.Graph, faults).Observation;
            Require(Compare.Equal(observed, Reference.Evaluate(result.Source!, faults)) &&
                observed.Effects.Length == 1 && (faults.Length == 0
                    ? observed.World["log"] == 5 && observed.Values["result"] == 12
                    : observed.Values.Count == 0 && observed.Failures is [{ Error: "injected" }]),
                "producer duplicated or failure hidden");
        }

        const string pair = "int Pair(int x,int y){return x+y;}";
        const string nested = "Pair(write(output.a,1),write(output.b,2))";
        var serial = Flow("serial int main(){var gate=check(1);var both=" + nested + ";return check(3);}" + pair);
        var effects = serial.Graph!.Nodes.Where(n => n.Op == "write").ToArray();
        var checks = serial.Graph.Nodes.Where(n => n.Op == "check").ToArray();
        Require(effects.Length == 2 && checks.Length == 2 &&
            effects.All(e => e.Success.Contains(checks[0].Id) && checks[1].Success.Contains(e.Id) &&
                !effects.Any(other => e.Success.Contains(other.Id))), "serial boundary split argument siblings");
        foreach (var program in new[]
        {
            "serial int main(){var gate=fail();return " + nested + ";}",
            "int main(){var n=0;if(n){return " + nested + ";}else{return 0;}}"
        })
            Require(Simulator.Execute(Flow(program + pair).Graph!, []).Observation.Effects.Length == 0,
                "guard or failed predecessor bypassed");

        var projection = Flow("""
            type Key(int); shape View{Key id;} record Row{int extra;Key id;}
            int main(){return Get(Row(0,Key(7)));} int Get(View row){return value(row.id);}
            """);
        Require(Simulator.Execute(projection.Graph!, []).Observation.Values["result"] == 7, "inline record projection");
    }

    private static void ComposedCalls()
    {
        const string code = """
            int main(){var __expr0=3;var n=Id(__expr0)+1;
                if(n){return (Send(n)+1)*Send(n-1);}else{return Send(0)+fail();}}
            int Id(int x){return x;}
            int Send(int x){return write(output.log,x);}
            """;
        var emit = Flow(code);
        var writes = emit.Graph!.Nodes.Where(n => n.Op == "write").ToArray();
        Require(writes.Length == 3 && writes[1].Order.Contains(writes[0].Id) &&
            writes.All(w => w.Guards.Length == 1 && emit.Origins[w.Id].CallSites is [var site] &&
                Slice(code, site) == "Send") &&
            EffectAnalysis.Analyze(emit.Source!).Single(s => s.Function == "main") is
                { MayWrite: ["log"], MayFail: true }, "lost call origins, guards or effects");
        foreach (var faults in new string[][] { [], [writes[0].Id], [writes[2].Id] })
        {
            var observation = Simulator.Execute(emit.Graph, faults).Observation;
            bool failed = faults.Contains(writes[0].Id);
            Require(Compare.Equal(observation, Reference.Evaluate(emit.Source!, faults)) &&
                observation.Effects.Length == 2 && observation.World["log"] == 3 &&
                (failed ? observation.Values.Count == 0 && observation.Failures.Length == 1
                        : observation.Values["result"] == 15 && observation.Failures.Length == 0),
                "repeated calls, settlement after failure or unselected arm");
        }

        var serial = Flow("""
            serial int main(){var gate=check(1);var x=read(input.a)+(read(input.b)*2);return write(output.total,x)+1;}
            """);
        var reads = serial.Graph!.Nodes.Where(n => n.Op == "read").ToArray();
        var permission = serial.Graph.Nodes.Single(n => n.Op == "check").Id;
        var run = Simulator.Execute(serial.Graph, []);
        Require(reads.Length == 2 && run.Trace.Any(f => reads.All(r => f.Eligible.Contains(r.Id))) &&
            reads.All(r => r.Success.Contains(permission)) && run.Observation.Values["result"] == 1,
            "independent operands must share permission without serializing each other");
        var blocked = Simulator.Execute(serial.Graph, [reads[0].Id]).Observation;
        Require(blocked.Effects is [{ Op: "read" }, { Op: "read" }] && blocked.Values.Count == 0,
            "write escaped failed serial expression");

        var tree = SyntaxTree.ParseText("""
            serial int Calc(int x){var n=10/x;if(x){return Read(n)+(Read(x)*2);}else{return Read(3)-1;}}
            """);
        var export = DataCompiler.AnalyzeLibrary(tree, ["Calc"],
            [new("Read", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "log" }]).Functions.Single();
        var calls = LibraryPlanning.Create(export).Steps.Where(s => s.Activity.Resource == "log").ToArray();
        int gate = export.Graph.Nodes.Single(n => n.Op == "Div").Id;
        Require(calls is [{ Activity.Guards: [1] }, { Activity.Guards: [1] }, { Activity.Guards: [-1] }] &&
            calls.All(c => c.Activity.After.Contains(gate)) && calls[1].Previous == calls[0].Activity.Id &&
            calls[2].Previous == calls[1].Activity.Id, "serial or guarded callback order");
    }

    private static void CompositionLimits()
    {
        foreach (int size in new[] { 64, 65 })
        foreach (string expr in new[]
        {
            "Id(1)" + string.Concat(Enumerable.Repeat("+1", size - 1)),
            "1+" + new string('(', size - 2) + "Id(1)" + new string(')', size - 2)
        })
        {
            var parsed = SyntaxTree.ParseText($"int f(){{return {expr};}}int Next(){{return 1;}}");
            Require(parsed.Diagnostics.IsEmpty && parsed.Root.DescendantNodes().Count(n =>
                n is InvocationSyntax or BinaryExpressionSyntax or ParenthesizedExpressionSyntax) == size &&
                parsed.Root.Functions is [_, { Name.Text: "Next" }], "mixed expression size or recovery");
        }
    }

    private static void DataArguments()
    {
        const string source = "text main(text s){return Hex(Utf8(Trim(s)));}";
        var tree = SyntaxTree.ParseText(source);
        var plan = TextCompiler.Analyze(tree).Plan;
        var data = DataCompiler.Analyze(tree).Graph!;
        DataVerifier.Verify(data);
        Require(plan is { Steps: [{ Op: "Trim", Left: 0 }, { Op: "Utf8", Left: 1 }, { Op: "Hex", Left: 2 }] } &&
            plan.Steps.Select(s => s.Span).SequenceEqual(data.Nodes.Select(n => n.Span)) &&
            Slice(source, data.Nodes[1].Span) == "Utf8(Trim(s))", "text and data operand order or spans");

        const string library = """
            serial int Run(int n){var prior=1/n;if(n){return First(Log(Log(1)),Log(3));}else{return -1;}}
            int First(int a,int b){return a;}
            """;
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(library), ["Run"],
            [new("Log", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "db" }]);
        var export = analysis.Functions.Single();
        var graph = export.Graph;
        var ops = LibraryPlanning.Create(export).Steps.Where(s => s.Activity.Resource == "db").ToArray();
        int gate = graph.Nodes.Single(n => n.Op == "Div").Id;
        Require(ops.Length == 3 && ops[0].Previous == null && ops[1].Previous == ops[0].Activity.Id &&
            ops[2].Previous == ops[1].Activity.Id && ops.All(s => s.Activity.Guards is [1] &&
                s.Activity.After.Contains(gate)) &&
            ops.Select(s => Slice(library, graph.Nodes[s.Activity.Id - 1].Span))
                .SequenceEqual(["Log(1)", "Log(Log(1))", "Log(3)"]), "ordered callback settlement or guard");
    }

    private static void InvalidArguments()
    {
        foreach (var (program, code) in new[]
        {
            ("int main(){return read(check(1));}", "MS3014"),
            ("int main(){return 1+read(check(1));}", "MS3014"),
            ("int main(){return opaque(1)+Missing(2);}", "MS3011"),
            ("type Key(int); int main(){return (Key(1))+1;}", "MS3040"),
            ("int main(){return 0;}int F(int n){return 1+(F(n)*2);}", "MS3015"),
            ("int main(){return add(1,__expr1);}", "MS3020"),
            ("int main(){return check(2147483648);}", "MS3016"),
            ("type Key(int); int main(){return check(Key(1)+1);}", "MS3040"),
            ("int main(){return 0;}int F(int n){return check(F(n));}", "MS3015")
        })
        {
            var tree = SyntaxTree.ParseText(program);
            var result = new Compilation(tree).Emit();
            Require(result.Graph == null && result.Diagnostics.Any(d => d.Code == code) &&
                result.Diagnostics.SequenceEqual(SemanticModel.Create(tree).Diagnostics), program);
        }
        const string forbidden = "int Main(){return 1;}int Hidden(){return 1+Length(ReadText(input.db));}";
        var library = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(forbidden), ["Main"]);
        Require(library.Functions.IsEmpty && library.Diagnostics is [{ Code: "MS5200" } denied] &&
            Slice(forbidden, denied.Span) == "ReadText", "arithmetic hid forbidden host access");
        const string bad = "text main(text s){return s;}text Unused(text x){return Trim(Utf8(x));}";
        var dormant = SyntaxTree.ParseText(bad);
        foreach (var diagnostics in new[] { TextCompiler.Analyze(dormant).Diagnostics,
            DataCompiler.Analyze(dormant).Diagnostics, DataCompiler.AnalyzeLibrary(dormant, ["main"]).Diagnostics })
            Require(diagnostics is [{ Code: "MS5108" } error] && Slice(bad, error.Span) == "Utf8(x)",
                "unused nested type error");
        var resource = SyntaxTree.ParseText("text main(text s){return ReadText(Trim(missing));}");
        Require(DataCompiler.Analyze(resource).Diagnostics is [{ Code: "MS5115" }, { Code: "MS5105" }],
            "invalid resource masked a nested failure");
        foreach (string expr in new[] { "check(1)", "call F(n)+1", "(call F(n))" })
            Require(!SyntaxTree.ParseText($"fn main(){{let x={expr};return{{y=x}};}}").Diagnostics.IsEmpty, "legacy grammar");
        static SyntaxTree Deep(int count) => SyntaxTree.ParseText("int main(){return check(" +
            string.Concat(Enumerable.Repeat("check(", count)) + "1" + new string(')', count + 1) + ";}int Next(){return 0;}");
        var deep = Deep(4096);
        Require(Deep(64).Diagnostics.IsEmpty && deep.Diagnostics.IsEmpty &&
            deep.Root.DescendantNodes().OfType<InvocationSyntax>().Count() == 4097 &&
            deep.Root.Functions is [_, { Name.Text: "Next" }], "nested calls lost syntax");
    }
}
