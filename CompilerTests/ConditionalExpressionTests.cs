// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class ConditionalExpressionTests
{
    public static void Test()
    {
        int schedules = Effects();
        Positions();
        Graphs();
        Errors();
        Console.WriteLine($"PASS conditional expressions, {schedules} schedules, nested guards, demand and limits");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Conditional expression: " + reason);
    }

    private static EmitResult Compile(string source)
    {
        var tree = SyntaxTree.ParseText(source);
        var result = new Compilation(tree).Emit();
        Require(result.Success && tree.ToFullString() == source && SemanticModel.Create(tree).Diagnostics.IsEmpty,
            string.Join(", ", result.Diagnostics));
        Verifier.Verify(result.Graph!);
        return result;
    }

    private static int Effects()
    {
        int count = 0;
        foreach (int flag in new[] { -1, 0, 1 })
        {
            string source = "int main(){var n=" + flag + ";return if(n){if(n<0){write(output.log,n)}" +
                "else{write(output.log,n)}}else{write(output.log,n)};}";
            var emit = Compile(source);
            var graph = emit.Graph!;
            var writes = graph.Nodes.Where(n => n.Op == "write").ToArray();
            int selected = flag == 0 ? 2 : flag < 0 ? 0 : 1;
            Require(writes is [{ Guards.Length: 2 }, { Guards.Length: 2 }, { Guards.Length: 1 }] &&
                writes[2].Order.SequenceEqual(writes.Take(2).Select(w => w.Id)), "order across skipped arms");
            foreach (var faults in new string[][] { [], [writes[selected].Id], [writes[(selected + 1) % 3].Id] })
            {
                var expected = Reference.Evaluate(emit.Source!, faults);
                Require(expected.Effects is [var e] && e.Id == writes[selected].Id &&
                    (faults.Contains(e.Id) ? expected.Values.Count == 0 && expected.Failures.Length == 1
                        : expected.Values["result"] == flag && expected.World["log"] == flag), "wrong selected effect");
                bool complete = Simulator.Visit(graph, faults, 10_000, run =>
                {
                    Require(Compare.Equal(expected, run.Observation), "schedule changed observation");
                    count++;
                    return true;
                });
                Require(complete, "incomplete schedule exploration");
            }
        }
        return count;
    }

    private static void Positions()
    {
        const string source = """
            int main(){var __expr0=1;var x=if(__expr0){2}else{fail()};
                if(if(x){1}else{0}){return Twice(if(x){x}else{3})+(if(x){1}else{0});}
                else{return 1/0;}}
            int Twice(int n){return n*2;}
            """;
        var flow = Compile(source);
        var run = Simulator.Execute(flow.Graph!, []).Observation;
        Require(run.Values["result"] == 5 && run.Failures.Length == 0, "initializer, predicate, argument or operand");
        int offset = source.IndexOf("if(x){x}", StringComparison.Ordinal);
        var tree = SyntaxTree.ParseText(source);
        Require(tree.FindNode(offset) is ConditionalExpressionSyntax choice &&
            source[choice.Span.Start..choice.Span.End] == "if(x){x}else{3}" &&
            choice.ChildNodes().SequenceEqual([choice.Condition, choice.Then, choice.Else]), "lossless navigation");

        var serial = Compile("serial int main(){var n=0;var x=if(n){1}else{fail()};return write(output.log,n);}");
        var failed = Simulator.Execute(serial.Graph!, []).Observation;
        Require(failed.Failures.Length == 1 && failed.Effects.Length == 0 && failed.Values.Count == 0,
            "serial successor escaped failed arm");
        var nominal = Compile("type Key(int);int main(){var k=if(1){Key(3)}else{Key(5)};return value(k);}");
        Require(Simulator.Execute(nominal.Graph!, []).Observation.Values["result"] == 3, "nominal result");
    }

    private static void Graphs()
    {
        const string source = """
            text main(text s){var n=Length(s);if(n){return if(n<2){ReadText(input.small)}else{s};}else{return s;}}
            """;
        var data = DataCompiler.Analyze(SyntaxTree.ParseText(source)).Graph!;
        DataVerifier.Verify(data);
        var read = data.Nodes.Single(n => n.Op == "ReadText");
        Require(read.Guards.SequenceEqual([data.Nodes.Single(n => n.Op == "Length").Id,
            data.Nodes.Single(n => n.Op == "Less").Id]), "outer guard lost");
        const string library = """
            int Price(int x){return if(x){if(x<2){Log(1)}else{Log(2)}}else{Log(3)};}
            """;
        var export = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(library), ["Price"],
            [new("Log", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "log" }]).Functions.Single();
        var calls = LibraryPlanning.Create(export).Steps.Where(s => s.Activity.Resource == "log").ToArray();
        Require(calls.Length == 3 && calls[0].Activity.Guards is [1, var test] &&
            calls[1].Activity.Guards.SequenceEqual([1, -test]) && calls[2].Activity.Guards is [-1] &&
            calls[1].Previous == calls[0].Activity.Id && calls[2].Previous == calls[1].Activity.Id,
            "ordered callback lost a guard or predecessor");
    }

    private static void Errors()
    {
        foreach (var expr in new[] { "if(x){}else{1}", "if(x){1}", "if(x){1;}else{2}", "if(x){1}else{}" })
        {
            var tree = SyntaxTree.ParseText($"int F(int x){{return {expr};}}int Next(){{return 0;}}");
            Require(!tree.Diagnostics.IsEmpty && tree.Root.Functions[^1].Name.Text == "Next", expr);
        }
        var bad = SyntaxTree.ParseText("int main(){return 1;}int Hidden(){return if(1){2}else{Bad()};}");
        Require(new Compilation(bad).Emit().Diagnostics is [{ Code: "MS3011" }] &&
            DataCompiler.AnalyzeLibrary(bad, ["main"]).Diagnostics is [{ Code: "MS5106" }], "unchecked dead arm");
        var mismatch = SyntaxTree.ParseText("int F(text s){return if(1){3}else{Trim(s)};}");
        Require(DataCompiler.AnalyzeLibrary(mismatch, ["F"]).Diagnostics is [{ Code: "MS5108" }], "mismatched kinds");
        var nominal = SyntaxTree.ParseText("type Key(int); int main(){return if(1){1}else{Key(1)};}");
        Require(new Compilation(nominal).Emit().Diagnostics is [{ Code: "MS3040" }], "nominal mismatch");

        static string Nest(int count, string inner) => string.Concat(Enumerable.Repeat("if(n){", count)) +
            inner + string.Concat(Enumerable.Repeat("}else{n}", count));
        foreach (int depth in new[] { 16, 17, 1024 })
        {
            var tree = SyntaxTree.ParseText("int F(int n){return " + Nest(depth, "n") + ";}");
            Require(tree.Diagnostics.IsEmpty &&
                tree.Root.DescendantNodes().OfType<ConditionalExpressionSyntax>().Count() == depth, "nested value arms");
        }
        foreach (int depth in new[] { 129, 130 })
        {
            string source = "";
            for (int i = 0; i < 9; i++)
                source += $"int F{i}(int n){{return " + Nest(i == 8 ? depth - 128 : 16, i == 8 ? "1" : $"F{i+1}(n)") + ";}";
            var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), ["F0"]);
            if (depth == 129) DataVerifier.VerifyLibrary(analysis.Functions.Single());
            else Require(analysis.Diagnostics.Any(d => d.Code == "MS5113"), "expanded guard limit");
        }
    }
}
