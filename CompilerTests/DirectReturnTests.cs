// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Typed return calls use the same binder and permissions as calls in a final binding.</summary>
internal static class DirectReturnTests
{
    public static void Test()
    {
        FlowCalls();
        Plans();
        Rejections();
        Limits();
        Console.WriteLine("PASS direct return calls, source spans, serial and branch permissions, dormant diagnostics");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException($"Direct returns: {reason}");
    }

    private static string Slice(string text, TextSpan span) => text[span.Start..span.End];

    private static EmitResult Flow(SyntaxTree tree)
    {
        var emit = new Compilation(tree).Emit();
        Require(emit.Success, string.Join(", ", emit.Diagnostics));
        Verifier.Verify(emit.Graph!);
        return emit;
    }

    private static void FlowCalls()
    {
        const string source = """
            /* 🍃 */ int main(){var __result=7;return Relay(/* keep */ __result);}
            int Relay(int x){return write(output.log,x);}
            """;
        var tree = SyntaxTree.ParseText(source);
        int offset = source.IndexOf("Relay(", StringComparison.Ordinal);
        Require(tree.ToFullString() == source && tree.FindNode(offset) is InvocationSyntax call &&
            ReferenceEquals(call, tree.Root.Functions[0].ReturnExpression) &&
            Slice(source, call.Span) == "Relay(/* keep */ __result)", "return call span");
        var target = SemanticModel.Create(tree).GetSymbolInfo(offset);
        Require(target is { Kind: SymbolKind.Function } &&
            target.Definition.Start == source.LastIndexOf("Relay", StringComparison.Ordinal) &&
            EditorModel.Create(tree).GetSymbolInfo(offset) == target, "return callee lookup");

        var emit = Flow(tree);
        Require(EffectAnalysis.Analyze(emit.Source!).All(f => f.MayWrite is ["log"] && f.MayFail),
            "lost effect summary through return call");
        const string id = "main/__result1/__result";
        var origin = emit.Origins[id];
        Require(origin.CallSites is [var site] && site == new TextSpan(offset, 5) &&
            Slice(source, origin.Span) == "write(output.log,x)", "caller or primitive origin");
        foreach (string[] faults in new string[][] { [], [id] })
        {
            var observation = Simulator.Execute(emit.Graph!, faults).Observation;
            Require(Compare.Equal(observation, Reference.Evaluate(emit.Source!, faults)) &&
                observation.Effects is [{ Id: id, Resource: "log" }] &&
                (faults.Length == 0
                    ? observation.Values["result"] == 7 && observation.World["log"] == 7
                    : observation.Values.Count == 0 && observation.World.Count == 0 &&
                        observation.Failures is [{ Id: id, Error: "injected" }]), "exactly one write attempt");
        }

        const string stop = "serial int main(){var n=7;var stop=fail();return ";
        foreach (string ending in new[] { "write(output.log,n);}", "Id(n);}int Id(int x){return x;}" })
        {
            var blocked = Flow(SyntaxTree.ParseText(stop + ending));
            var observed = Simulator.Execute(blocked.Graph!, []).Observation;
            Require(observed.Values.Count == 0 && observed.Effects.Length == 0 &&
                observed.Failures is [{ Id: "main/stop" }], "serial return escaped a failed predecessor");
        }

        var guarded = Flow(SyntaxTree.ParseText("""
            int main(){var n=0;if(n){return Send(n);}else{return n;}}
            int Send(int n){return write(output.log,n);}
            """));
        var run = Simulator.Execute(guarded.Graph!, []);
        Require(run.Observation.Values["result"] == 0 && run.Observation.Effects.Length == 0 &&
            run.Trace.Any(f => f.State == "skipped"), "unselected helper ran");
    }

    private static void Plans()
    {
        const string source = "text main(text s){return Clean(s);}text Clean(text x){return Trim(x);}";
        var tree = SyntaxTree.ParseText(source);
        var plan = TextCompiler.Analyze(tree).Plan;
        Require(plan is { Result: 1, Steps: [{ Op: "Trim", Left: 0 } step] } &&
            Slice(source, step.Span) == "Trim(x)", "text step origin or multiplicity");
        var data = DataCompiler.Analyze(tree).Graph!;
        DataVerifier.Verify(data);
        Require(data.Nodes is [{ Op: "Trim", Inputs: [0], CallSites: [var caller] } node] &&
            Slice(source, caller) == "Clean(s)" && node.Span == plan!.Steps[0].Span, "data call origin");

        const string library = """
            serial int Run(int n){var gate=10/n;return Read(n);}
            int Read(int x){return Fetch(x);}
            """;
        var result = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(library), ["Run"],
            [new("Fetch", TextKind.Int, TextKind.Int, ClrEffect.Read)]);
        var export = result.Functions.Single();
        DataVerifier.VerifyLibrary(export);
        var request = export.Graph.Nodes.Single(n => n.Op == "ClrCall");
        var gate = export.Graph.Nodes.Single(n => n.Op == "Div");
        Require(export.IsAsync && request.After.Contains(gate.Id) &&
            request.CallSites is [var site] && Slice(library, site) == "Read(n)" &&
            Slice(library, request.Span) == "Fetch(x)", "library callback gate and origin");
    }

    private static void Rejections()
    {
        foreach (string expression in new[] { "Id(Id(x),)", "Id(,1)", "Id(x)+", "call Id(x)" })
            Require(!SyntaxTree.ParseText($"int F(int x){{return {expression};}}").Diagnostics.IsEmpty,
                $"accepted unsupported syntax {expression}");
        var member = SyntaxTree.ParseText("int F(int x){return x.Id(1);}");
        Require(member.Diagnostics.IsEmpty &&
            DataCompiler.AnalyzeLibrary(member, ["F"]).Diagnostics.Any(d => d.Code == "GV2011"),
            "receiver syntax must remain unavailable to legacy libraries");
        var damaged = SyntaxTree.ParseText("int F(int x){return Id(x\nint Next(){return 1;}");
        Require(!damaged.Diagnostics.IsEmpty && damaged.Root.Functions is [_, { Name.Text: "Next" }],
            "unfinished return consumed following function");
        var dormant = SyntaxTree.ParseText("int main(){return 1;}int Bad(int x){return Bad(x);}");
        Require(new Compilation(dormant).Emit().Diagnostics is [{ Code: "MS3015" }] &&
            DataCompiler.AnalyzeLibrary(dormant, ["main"]).Diagnostics is [{ Code: "MS5110" }],
            "unreachable recursive return");
        const string wrong = "text main(text s){return s;}text Unused(text s){return Utf8(s);}";
        var error = SyntaxTree.ParseText(wrong);
        var bad = TextCompiler.Analyze(error);
        Require(bad.Plan == null && bad.Diagnostics is [{ Code: "MS5109" } diagnostic] &&
            Slice(wrong, diagnostic.Span) == "Utf8(s)" &&
            DataCompiler.Analyze(error).Diagnostics is [{ Code: "MS5109" }], "unreachable wrong return type");
    }

    private static void Limits()
    {
        // One terminal Trim must be charged exactly once even if earlier results go unused.
        static SyntaxTree Many(int count) => SyntaxTree.ParseText("text main(text s){" +
            string.Concat(Enumerable.Range(0, count).Select(i => $"var t{i}=Trim(s);")) + "return Trim(s);}");
        var exact = Many(255);
        Require(TextCompiler.Analyze(exact).Plan is { Steps.Length: 256, Result: 256 } &&
            DataCompiler.Analyze(exact).Graph is { Nodes.Length: 256, Result: 256 }, "step limit at 256");
        var over = Many(256);
        Require(TextCompiler.Analyze(over).Diagnostics is [{ Code: "MS5111" } error] &&
            error.Span.Start == over.SourceText.Text.LastIndexOf("Trim", StringComparison.Ordinal) &&
            DataCompiler.Analyze(over).Diagnostics is [{ Code: "MS5111" }], "unbudgeted return call");
    }
}
