// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Cross-check source expectations at binding, emission and execution boundaries.</summary>
/// <remarks>
/// The normal suite enumerates all binary callback kind pairs for an int result.
/// MONADSHARP_STRESS=1 widens nominal identity, identifier edits and arithmetic vectors.
/// Execution uses the default schedule. Identifier edits check agreement between layers,
/// while the extraction cases additionally predict values, effects and failures directly.
/// </remarks>
internal static class SemanticBoundaryTests
{
    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        DeepBindingTests.Test(stress ? 20000 : 4096);
        int errors = ScopeAndDiagnostics();
        int nominal = NominalMatrix(stress ? 24 : 6);
        int library = CallbackMatrix();
        int mutations = IdentifierEdits(stress);
        int observations = Extraction(stress ? 1024 : 32);
        Console.WriteLine($"PASS semantic boundaries: {errors} diagnostic cases, {nominal} nominal pairs, " +
            $"{library} callback cases, {mutations} identifier edits, {observations} observations");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Semantic boundary: " + message);
    }

    private static SyntaxTree Parse(string source)
    {
        var tree = SyntaxTree.ParseText(source);
        Require(tree.Diagnostics.IsEmpty, $"bad fixture {source}\n{string.Join(", ", tree.Diagnostics)}");
        return tree;
    }

    // A valid parse followed by a failed bind must not expose even unrelated symbols.
    // A trivia-only prefix changes UTF-16 positions, but neither codes nor messages.
    private static void Reject(string marked, string code)
    {
        int start = marked.IndexOf('['), end = marked.IndexOf(']');
        var source = marked.Remove(end, 1).Remove(start, 1);
        var tree = Parse(source);
        const string prefix = "/* 🌱 */\r\n";
        var moved = tree.WithChanges([new TextChange(new(0, 0), prefix)]);
        var first = Check(tree, 0);
        Require(first == Check(moved, prefix.Length) && first == Check(tree, 0),
            $"unstable diagnostics for {source}");

        Diagnostic Check(SyntaxTree current, int offset)
        {
            var model = SemanticModel.Create(current);
            var binding = Binder.Bind(current.Root);
            var emit = new Compilation(current).Emit();
            Require(binding.Source == null && emit.Source == null && emit.Graph == null &&
                model.Diagnostics.SequenceEqual(binding.Diagnostics) && emit.Diagnostics.SequenceEqual(binding.Diagnostics) &&
                binding.Diagnostics is [var d] && d.Code == code && d.Span == new TextSpan(start + offset, end - start - 1),
                $"expected {code} at {marked}, got {string.Join(", ", binding.Diagnostics)}");
            Require(current.Tokens.All(t => model.GetSymbolInfo(t.Span.Start) == null), "partial symbol index");
            return binding.Diagnostics[0] with { Span = new(start, end - start - 1) };
        }
    }

    private static int ScopeAndDiagnostics()
    {
        const string main = "int main(){return 1;}";
        (string Code, string Body)[] cases =
        [
            ("MS3006", "int F(int x){par scope{var [x]=1;}return x;}"),
            ("MS3006", "int F(int x){if(x){var t=0;return t;}else{var [t]=1;return x;}}"),
            ("MS3006", "int F(int x){if b(x){par p{var y=1;}}var [y]=2;return x;}"),
            ("MS3021", "int F(int x){serial b{var y=x;}return [b];}"),
            ("MS3022", "int F(int x){var t=[t]+x;return t;}"),
            ("MS3022", "int F(int x){var t=[y];par b{var y=x;}return t;}"),
            ("MS3023", "int F(int x){if(x){return [y];}else{var y=0;return y;}}"),
            ("MS3023", "int F(int x){if(x){serial b{var y=0;}return y;}else{return [y];}}"),
            ("MS3023", "int F(int x){if(x<[y]){var y=0;return y;}else{return x;}}"),
            ("MS3035", "int F(int x){var [Later]=x;return x;}int Later(){return 2;}"),
            ("MS3035", "int F(int x){var read=x;var y=[read](input.read);return y;}"),
            ("MS3015", "int F(int x){var y=G(x);return y;}int G(int x){var z=[F](x);return z;}"),
            ("MS3020", "int F(int x){if(x<0){return x;}else{return [unknown];}}")
        ];
        foreach (var (code, body) in cases) Reject(main + body, code);

        // A sibling arm is a distinct scope, even when an identifier is also a built-in.
        var model = SemanticModel.Create(Parse(main + """
            int F(int x){if(x){var read=x;return read;}else{var y=read(input.read);return y;}}
            """));
        Require(model.Diagnostics.IsEmpty, "sibling shadowing escaped");
        var uses = model.SyntaxTree.Tokens.Where(t => t.Text == "read")
            .Select(t => model.GetSymbolInfo(t.Span.Start)).ToArray();
        Require(uses is [{ Kind: SymbolKind.Local }, _, null, null] && uses[0] == uses[1],
            "declaration, use, builtin and resource identities");
        return cases.Length;
    }

    private static int NominalMatrix(int size)
    {
        // Equal representations and matching names in distinct scopes cannot grant conversions.
        string types = string.Concat(Enumerable.Range(0, size).Select(i => $"type T{i}(int);"));
        for (int i = 0; i < size; i++)
        for (int j = 0; j < size; j++)
        {
            string prefix = types + $"int main(){{return 17;}} T{i} Pass(T{i} x){{return x;}}";
            string body = $"T{i} Dormant(T{j} x){{par outer{{var alias=x;}}var result=Pass([alias]);return result;}}";
            if (i != j) Reject(prefix + body, "MS3040");
            else
            {
                var tree = Parse(prefix + body.Replace("[alias]", "alias"));
                var model = SemanticModel.Create(tree);
                var emitted = new Compilation(tree).Emit();
                Require(model.Diagnostics.IsEmpty && emitted.Graph?.Nodes.Length == 1, "unexpected dormant work");
                var symbols = tree.Tokens.Where(t => t.Text == "x")
                    .Select(t => model.GetSymbolInfo(t.Span.Start)).ToArray();
                Require(symbols is [{ Kind: SymbolKind.Parameter }, _, { Kind: SymbolKind.Parameter }, _] &&
                    symbols[0] == symbols[1] && symbols[2] == symbols[3] && symbols[0] != symbols[2],
                    "parameter identity lost across helpers");
            }
        }
        return size * size;
    }

    private static int CallbackMatrix()
    {
        int count = 0;
        TextKind[] kinds = [TextKind.Int, TextKind.Text, TextKind.Bytes, TextKind.Lines];
        static string Spelling(TextKind kind) => kind.ToString().ToLowerInvariant();
        foreach (var left in kinds)
        foreach (var right in kinds)
        foreach (var effect in new[] { ClrEffect.Pure, ClrEffect.Read })
        {
            var contract = new ClrImport("Provider", left, TextKind.Int, effect, right);
            const string entry = "int Public(int v){return v;}";
            foreach (var actualLeft in kinds)
            foreach (var actualRight in kinds)
            {
                string a = Spelling(actualLeft), b = Spelling(actualRight);
                string text = entry + $"int Hidden({a} a,{b} b){{var n=Provider(a,b);return n;}}";
                var tree = Parse(text);
                var result = DataCompiler.AnalyzeLibrary(tree, ["Public"], [contract]);
                if (actualLeft == left && actualRight == right)
                {
                    Require(result.Diagnostics.IsEmpty && result.Functions is [{ IsAsync: false, ClrImports.IsEmpty: true }],
                        "unreferenced callback polluted the exported ABI");
                    var exposed = DataCompiler.AnalyzeLibrary(tree, ["Hidden"], [contract]);
                    Require(exposed.Diagnostics.IsEmpty && exposed.Functions is [var export] &&
                        export.IsAsync == (effect == ClrEffect.Read) && export.ClrImports.SequenceEqual([contract]) &&
                        export.Graph.Nodes is [_, _, { Op: "ClrCall", Inputs: [1, 2], Resource: "Provider" }],
                        "callback signature, argument order or effect drifted");
                    DataVerifier.VerifyLibrary(exposed.Functions.Single());
                }
                else
                {
                    int offset = text.IndexOf("a,b);", StringComparison.Ordinal);
                    var expected = new List<TextSpan>();
                    if (actualLeft != left) expected.Add(new(offset, 1));
                    if (actualRight != right) expected.Add(new(offset + 2, 1));
                    Require(result.Functions.IsEmpty && result.Diagnostics.All(d => d.Code == "MS5108") &&
                        result.Diagnostics.Select(d => d.Span).SequenceEqual(expected),
                        $"bad dormant callback {a},{b} as {left},{right}: {string.Join(", ", result.Diagnostics)}");
                }
                count++;
            }
        }
        return count;
    }

    // A single edit can change a type, field, helper, resource or local use.
    // Check agreement at each successful boundary without assuming every edit is invalid.
    private static int IdentifierEdits(bool stress)
    {
        string[] fixtures =
        [
            "type Id(int); record R implements I{Id N;int K;} interface I{Id N;} " +
            "int main(){var n=0;var a=Id(n);var b=R(a,n);var c=F(b);var y=value(c);return y;} " +
            "Id F(I row){return row.N;}",
            "shape S{int K;} record R{int K;int L;} " +
            "int main(){var x=7;var y=R(x,x);var z=F(y,x);return z;} " +
            "int F(S row,int b){if(row.K<b){var c=write(output.c,row.K);return c;}else{return b;}}",
            "fn main(){let t=read(input);let y=call F(t);let z=write(output,y.r);return {result=z};} " +
            "fn F(x){let y=add(x,x);return {r=y,s=x};}",
            "text main(text x){var t=ParseInt(x);var z=F(t,t);var s=FormatInt(z);return s;} " +
            "int F(int x,int y){if(x<y){return y;}else{var a=1;var b=G(y);return a+b;}} " +
            "serial int G(int v){return v;}",
            "int main(){var x=1;var y=2;var z=F(x,y);return z;} " +
            "serial int F(int x,int y){par a{var b=check(x);var t=write(output.x,y);}" +
            "if(b<t){return G(y);}else{return b+t;}} int G(int v){return v;}"
        ];
        string[] extra = ["unknown", "int", "type", "var", "value", "opaque", "add", "copy", "read", "check",
            "input", "__less", "__yes", "__limit", "__expr0", "__field0_K", "select", "record", "interface"];
        int count = 0;
        foreach (var fixture in fixtures)
        {
            var original = Parse(fixture);
            var ids = original.Tokens.Where(t => t.Kind == TokenKind.Identifier).ToArray();
            var names = stress ? ids.Select(t => t.Text).Concat(extra).Distinct(StringComparer.Ordinal).ToArray()
                : new[] { "unknown", "x", "read", "__less" };
            foreach (var id in ids)
            foreach (var name in names)
            {
                if (name == id.Text) continue;
                var tree = original.WithChanges([new(id.Span, name)]);
                if (!tree.Diagnostics.IsEmpty) continue; // Only syntactically valid edits exercise the binder.
                count++;
                var model = SemanticModel.Create(tree);
                var binding = Binder.Bind(tree.Root);
                string text = tree.SourceText.Text;
                Require(model.Diagnostics.SequenceEqual(binding.Diagnostics) &&
                    binding.Diagnostics.IsEmpty == (binding.Source != null), $"inconsistent diagnostic boundary: {text}");
                if (binding.Source is { } source)
                {
                    var emitted = new Compilation(tree).Emit();
                    Require(emitted.Success, $"unexpected lowering error: {text}");
                    Verifier.Verify(emitted.Graph!);
                    EffectAnalysis.Analyze(source);
                    Require(Compare.Equal(Reference.Evaluate(source, []), Simulator.Execute(emitted.Graph!, []).Observation),
                        $"semantics after edit: {text}");
                }
                var library = DataCompiler.AnalyzeLibrary(tree, ["main"]);
                Require(library.Diagnostics.IsEmpty == (library.Functions.Length == 1), $"library boundary: {text}");
                foreach (var export in library.Functions) DataVerifier.VerifyLibrary(export);
                var data = DataCompiler.Analyze(tree);
                Require(data.Diagnostics.IsEmpty == (data.Graph != null), $"data boundary: {text}");
                if (data.Graph != null) DataVerifier.Verify(data.Graph);
            }
        }
        return count;
    }

    private static int Extraction(int pairs)
    {
        int count = 0;
        int[] edges = [int.MinValue, -31, -1, 0, 1, 31, int.MaxValue];
        for (int i = 0; i < pairs; i++)
        {
            int left = i < edges.Length ? edges[i] : unchecked(i * 1_000_000_007);
            int right = i % 5 == 0 ? left : edges[(3 * i + 1) % edges.Length];
            bool low = left < right;
            int amount = unchecked(low ? left * 17 - right : right * 31 + left);
            string resource = low ? "low" : "high";
            // Deliberate collisions with synthetic comparison, choice and expression names.
            const string logic = """
                var __choice=0;var __expr0=1;var __yes=2;var __no=3;
                if(__less<__limit){
                    var a=__less*17-__limit;var debit=write(output.low,a);return debit;
                }else{
                    var b=__limit*31+__less;var credit=write(output.high,b);return credit;
                }
                """;
            string values = FormattableString.Invariant($"var __less={left};var __limit={right};");
            string inline = "int main(){" + values + logic + "}";
            string helper = "int main(){" + values + "var q=Choose(__less,__limit);return q;}" +
                "int Choose(int __less,int __limit){" + logic + "}";
            foreach (var program in new[] { inline, helper })
            {
                var emitted = new Compilation(Parse(program + """
                    serial int Unused(){var r=read(input.audit);var o=opaque(r);return o;}
                    """)).Emit();
                Require(emitted.Success, $"emission failed {program}: {string.Join(", ", emitted.Diagnostics)}");
                var graph = emitted.Graph!;
                Verifier.Verify(graph);
                var summaries = EffectAnalysis.Analyze(emitted.Source!);
                Require(summaries.Single(x => x.Function == "main") is
                    { MayRead.IsEmpty: true, MayWrite: ["high", "low"], Opaque: false, MayFail: true } &&
                    summaries.Single(x => x.Function == "Unused") is
                    { Serial: true, MayRead: ["audit"], Opaque: true, MayFail: true }, "effect leakage or loss");
                string prefix = program == inline ? "main/" : "main/q/";
                string selected = prefix + (low ? "debit" : "credit");
                string dormant = prefix + (low ? "credit" : "debit");
                foreach (string[] faults in new string[][] { [], [selected], [dormant] })
                {
                    bool failed = faults.Contains(selected);
                    var expected = new Observation(failed ? [] : new() { ["result"] = amount },
                        [new(selected, resource, "write", failed ? null : amount, failed ? "injected" : null)],
                        failed ? [new(selected, "injected")] : [],
                        failed ? [] : new() { [resource] = amount });
                    var actual = Simulator.Execute(graph, faults);
                    Require(Compare.Equal(expected, actual.Observation) &&
                        Compare.Equal(expected, Reference.Evaluate(emitted.Source!, faults)),
                        $"extraction case {i}, {selected}, faults [{string.Join(",", faults)}]: {program}");
                    count++;
                }
            }
        }
        return count;
    }
}
