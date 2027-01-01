// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Source-level predictions independent of the binder, verifier and reference evaluator.</summary>
internal static class SemanticAdversaryTests
{
    public static void Test()
    {
        ProjectedRecords();
        TypePairs();
        GuardedCompletion();
        NestedCalls();
        Console.WriteLine("PASS semantic adversary, record projections, branch types, guarded completion and nested calls");
    }

    private static void Require(bool ok, string reason, string source)
    {
        if (!ok) throw new InvalidOperationException($"{reason}\n{source}");
    }

    // Project through a declared interface or a structural view, then through
    // a narrower shape. The discarded field still matters to serial completion.
    private static void ProjectedRecords()
    {
        string[] fields = ["Metric key", "int flag", "int extra"];
        string[] args = ["id", "branch", "pending"];
        foreach (int first in Enumerable.Range(0, 3))
        foreach (int second in Enumerable.Range(0, 3).Where(i => i != first))
        foreach (bool nominal in new[] { false, true })
        foreach (bool serial in new[] { false, true })
        foreach (int flag in new[] { -7, 0 })
        {
            int[] order = [first, second, 3 - first - second];
            string layout = string.Join(";", order.Select(i => fields[i]));
            string values = string.Join(",", order.Select(i => args[i]));
            string source = $$"""
                type Metric(int); type Other(int);
                shape Key { Metric key; }
                {{(nominal ? "interface" : "shape")}} View { int flag; Metric key; }
                record Row {{(nominal ? "implements View" : "")}} { {{layout}}; }
                int main(){
                    var __field0_key=41; var id=Metric(__field0_key);
                    var branch={{flag}}; var pending=read(input.lag);
                    {{(serial ? "serial" : "par")}} build {
                        var row=Row({{values}}); var score=Relay(row); var sent=write(output.log,score);
                    }
                    return sent;
                }
                int Relay(View item){
                    var k=Extract(item);
                    if(item.flag){return k-9;}else{return 9-k;}
                }
                int Extract(Key p){var raw=value(p.key);return raw;}
                """;
            var emit = new Compilation(SyntaxTree.ParseText(source)).Emit();
            Require(emit.Success, string.Join(", ", emit.Diagnostics), source);
            var graph = emit.Graph!;
            int expected = flag == 0 ? -32 : 32;
            var read = graph.Nodes.Single(n => n.Op == "read");
            Require(read.Resource == "lag", "lost input resource", source);
            Check(Simulator.Execute(graph, []), true, 0);
            Check(Simulator.Pause(graph, [], [read.Id]), !serial, 0);
            Check(Simulator.Execute(graph, [read.Id]), !serial, 1);

            void Check(Run run, bool publish, int failures)
            {
                var seen = run.Observation;
                Require(seen.Failures.Length == failures &&
                    seen.Values.TryGetValue("result", out int value) == publish &&
                    seen.World.TryGetValue("log", out int stored) == publish &&
                    (!publish || value == expected && stored == expected), "projection or permission", source);
            }

            // Keep the representation identical while changing just the nominal identity.
            string wrongId = source.Replace("var id=Metric(", "var id=Other(");
            Reject(wrongId, "MS3040");
            // Repair the constructor. The mismatch now belongs to the declared
            // contract or structural projection, even for a reordered layout.
            string wrongRow = wrongId.Replace("{ " + layout + "; }",
                "{ " + layout.Replace("Metric key", "Other key") + "; }");
            Reject(wrongRow, nominal ? "MS3054" : "MS3058");
            Reject(source.Replace("Extract(item)", "item.extra"), "MS3056");
            if (nominal) Reject(source.Replace("implements View", ""), "MS3058");
        }
    }

    private static void Reject(string source, string code)
    {
        var tree = SyntaxTree.ParseText(source);
        var emit = new Compilation(tree).Emit();
        Require(tree.Diagnostics.IsEmpty && emit.Graph == null && emit.Source == null &&
            emit.Diagnostics.Any(d => d.Code == code), $"expected {code}", source);
    }

    // A constant predicate never erases an ill-typed argument. The two
    // calls to Id must keep their own parameter bindings.
    private static void TypePairs()
    {
        string[] kinds = ["text", "int", "bytes", "lines"];
        foreach (string result in kinds)
        foreach (string left in kinds)
        foreach (string right in kinds)
        {
            string source = $$"""
                {{result}} Pick({{left}} x,{{right}} y){
                    var flag=0;
                    if(flag){var a=Id(x);return a;}else{var b=Id(y);return b;}
                }
                {{result}} Id({{result}} z){return z;}
                """;
            var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), ["Pick"]);
            var expected = new List<int>();
            if (left != result) expected.Add(source.IndexOf("Id(x)", StringComparison.Ordinal) + 3);
            if (right != result) expected.Add(source.IndexOf("Id(y)", StringComparison.Ordinal) + 3);
            Require(analysis.Diagnostics.All(d => d.Code == "MS5108" && d.Span.Length == 1) &&
                analysis.Diagnostics.Select(d => d.Span.Start).SequenceEqual(expected) &&
                analysis.Functions.Length == (expected.Count == 0 ? 1 : 0), "signature/diagnostic mismatch", source);
            if (expected.Count == 0)
            {
                var graph = analysis.Functions.Single().Graph;
                var select = graph.Nodes[graph.Result - 1];
                Require(select is { Op: "Select", Inputs: [_, 1, 2] }, "lost distinct forwarded operands", source);
                if (result == "int")
                {
                    var reversed = select with { Inputs = [select.Inputs[0], 2, 1] };
                    var damaged = graph with { Nodes = graph.Nodes.SetItem(select.Id - 1, reversed) };
                    Require(Evaluate(graph, [41, -9]) == -9 && Evaluate(damaged, [41, -9]) == 41,
                        "reversed operands escaped detection", source);
                }
            }
        }
    }

    private static void GuardedCompletion()
    {
        foreach (bool serial in new[] { false, true })
        foreach (bool invert in new[] { false, true })
        {
            const string forced = "var unused=Relay(x,d);return x-3;";
            const string other = "return 5-x;";
            string source = $$"""
                int Pick(int flag,int x,int d){
                    if(flag){ {{(invert ? other : forced)}} }else{ {{(invert ? forced : other)}} }
                }
                int Relay(int a,int b){ var ignored=Check(a,b);return b; }
                {{(serial ? "serial" : "")}} int Check(int n,int divisor){var test=n/divisor;return n;}
                """;
            var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), ["Pick"]);
            Require(analysis.Diagnostics.IsEmpty, string.Join(", ", analysis.Diagnostics), source);
            var graph = analysis.Functions.Single().Graph;
            if (serial)
            {
                var damaged = graph with { Nodes = [.. graph.Nodes.Select(n => n with { After = [] })] };
                Require(Evaluate(damaged, [invert ? 0 : 1, 17, 0]) == 14,
                    "removing serial prerequisites should hide the forced failure", source);
            }
            foreach (int flag in new[] { int.MinValue, 0, 1 })
            foreach (int divisor in new[] { -1, 0, 1 })
            {
                bool chosen = (flag != 0) != invert;
                int? expected = chosen && serial && divisor == 0 ? null : chosen ? 14 : -12;
                Require(Evaluate(graph, [flag, 17, divisor]) == expected,
                    $"completion mismatch for flag={flag}, divisor={divisor}", source);
            }
        }
    }

    // Expand the same helper twice with swapped arguments under opposite
    // guards. Reuse the outer predicate as an ordinary integer in one call.
    private static void NestedCalls()
    {
        int[] edges = [int.MinValue, -1, 0, 1, int.MaxValue];
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        foreach (bool serial in new[] { false, true })
        {
            string source = $$"""
                int Pick(int a,int b,int x,int y){
                    if(a){var left=Inner(a,x,y);return left;}
                    else{var right=Inner(b,y,x);return right;}
                }
                int Inner(int flag,int n,int d){
                    if(flag < d){var ignored=Gate(n,d);return n*17-d;}
                    else{return d-2*n;}
                }
                {{(serial ? "serial" : "")}} int Gate(int n,int d){var check=n/d;return n;}
                """;
            var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), ["Pick"]);
            Require(analysis.Diagnostics.IsEmpty, string.Join(", ", analysis.Diagnostics), source);
            var graph = analysis.Functions.Single().Graph;
            foreach (int a in edges)
            foreach (int b in edges)
            foreach (int x in edges)
            foreach (int y in edges)
                Check(a, b, x, y);
            if (stress)
            {
                var random = new Random(1741);
                int Next() => (int)random.NextInt64(int.MinValue, (long)int.MaxValue + 1);
                for (int i = 0; i < 16384; i++)
                    Check(i % 2 == 0 ? 0 : Next(), Next(), i % 3 == 0 ? 0 : Next(), i % 5 == 0 ? 0 : Next());
            }

            void Check(int a, int b, int x, int y)
            {
                var (flag, n, d) = a != 0 ? (a, x, y) : (b, y, x);
                int? expected = flag < d && serial && d == 0 ? null :
                    unchecked((int)(flag < d ? 17L * n - d : d - 2L * n));
                int? actual = Evaluate(graph, [a, b, x, y]);
                if (actual != expected)
                    throw new InvalidOperationException(
                        $"Pick({a},{b},{x},{y}) expected {expected?.ToString() ?? "fault"}, got {actual?.ToString() ?? "fault"}\n{source}");
            }
        }
    }

    // A small pure graph interpreter. A demanded failure aborts, a disabled
    // prerequisite is neutral, and a skipped slot may never supply a value.
    private static int? Evaluate(DataGraph graph, int[] args)
    {
        var cache = new Dictionary<int, int?>();
        int Value(int id) => Visit(id) ?? throw new InvalidOperationException("used a skipped operand");
        int? Visit(int id)
        {
            if (cache.TryGetValue(id, out int? known)) return known;
            var node = graph.Nodes[id - 1];
            foreach (int guard in node.Guards)
                if ((Value(Math.Abs(guard)) != 0) != (guard > 0)) return cache[id] = null;
            foreach (int prior in node.After) Visit(prior);
            int Input(int index) => Value(node.Inputs[index]);
            return cache[id] = node.Op switch
            {
                "Parameter" => args[node.Literal!.Value],
                "Const" => node.Literal!.Value,
                "Copy" => Input(0),
                "Select" => Input(Input(0) == 0 ? 2 : 1),
                "Less" => Input(0) < Input(1) ? 1 : 0,
                "Mul" => unchecked(Input(0) * Input(1)),
                "Sub" => unchecked(Input(0) - Input(1)),
                "Div" => unchecked((int)((long)Input(0) / Input(1))),
                _ => throw new InvalidOperationException(node.Op)
            };
        }
        try { return Value(graph.Result); }
        catch (DivideByZeroException) { return null; }
    }
}
