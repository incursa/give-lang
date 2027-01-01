// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class ResourceTests
{
    public static void Test()
    {
        EquivalentGraphs();
        LiteralOrField();
        InvalidResources();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static EmitResult Compile(string text)
    {
        var emit = new Compilation(SyntaxTree.ParseText(text)).Emit();
        Require(emit.Success, $"Rejected {text}: {string.Join(", ", emit.Diagnostics)}");
        return emit;
    }

    private static void EquivalentGraphs()
    {
        const string text = """
            int main() {
                var standard = read(input /* 🌿 */ . standard);
                var express = read(input.Express);
                var total = standard + express;
                var shown = write(output. /* result */ total, total);
                return shown;
            }
            """;
        string plain = text.Replace("input /* 🌿 */ . ", "").Replace("input.", "").Replace("output. /* result */ ", "");
        foreach (string prefix in new[] { "", "serial " })
        {
            string source = prefix + text;
            var qualified = Compile(source);
            var original = Compile(prefix + plain);
            Require(Validation.SameGraph(original.Graph!, qualified.Graph!), "Qualification changed dependencies");
            var effects = EffectAnalysis.Analyze(qualified.Source!).Single();
            Require(effects.MayRead.SequenceEqual(["Express", "standard"]) && effects.MayWrite.SequenceEqual(["total"]),
                "Resource names changed during effect analysis");
            foreach (var node in qualified.Graph!.Nodes.Where(n => n.Resource != null))
            {
                var location = qualified.Locations[node.Location + "/resource"];
                string context = node.Resource + (node.Op == "read" ? ")" : ",");
                Require(location == new TextSpan(source.IndexOf(context, StringComparison.Ordinal), node.Resource!.Length),
                    $"Wrong resource span for {node.Id}");
            }
        }

        // Both spellings must share one settlement history, even without a value edge.
        var mixed = Compile("int main(){var a=read(input.db); var b=read(db); return b;}");
        Require(mixed.Graph!.Nodes[1] is { Order: ["main/a"], Inputs: [], Success: [] },
            "A qualified resource changed ordering or introduced a value or success edge");
    }

    private static void LiteralOrField()
    {
        const string text = """
            record Row { int standard; int total; }
            int main() {
                var seed = 3;
                var input = Row(seed, seed);
                var output = Row(seed, seed);
                var loaded = read(input.standard);
                var saved = write(output.total, input.standard);
                return output.total;
            }
            """;
        var tree = SyntaxTree.ParseText(text);
        var emit = new Compilation(tree).Emit();
        var model = SemanticModel.Create(tree);
        Require(emit.Success && model.Diagnostics.IsEmpty, "Record and resource names should coexist");
        foreach (var (spelling, index) in new[] { ("input.standard", 3), ("output.total", 4) })
        {
            int literal = text.IndexOf(spelling, StringComparison.Ordinal);
            int value = text.LastIndexOf(spelling, StringComparison.Ordinal);
            int member = spelling.IndexOf('.') + 1;
            var span = emit.Locations[$"/functions/0/body/{index}/resource"];
            Require(span == new TextSpan(literal + member, spelling.Length - member), "Resource span selected a field use");
            for (int i = 0; i < spelling.Length; i++)
                Require(model.GetSymbolInfo(literal + i) == null, "A literal resource exposed a source definition");
            Require(model.GetSymbolInfo(value)?.Kind == SymbolKind.Local &&
                model.GetSymbolInfo(value + member)?.Kind == SymbolKind.Field, "A record reference lost its definition");
        }
        var write = emit.Graph!.Nodes.Single(n => n.Op == "write");
        Require(write.Resource == "total" && write.Inputs.Single() == emit.Graph.Nodes.First(n => n.Op == "copy").Id,
            "The second argument of write must resolve as an ordinary value");

        // A legacy helper named read still accepts a normal result port as its argument.
        Compile("fn main(){let input=call f();let r=call read(input.x);return {x=r.x};}" +
            "fn f(){let n=1;return {x=n};} fn read(n){return {x=n};}");
    }

    private static void InvalidResources()
    {
        foreach (string call in new[] { "read(output.db)", "read(Input.db)", "read(row.db)",
            "write(input.db,n)", "write(Output.db,n)", "write(row.db,n)" })
            Reject($"int main(){{var n=1;var x={call};return x;}}", "MS3014", "db");

        Reject("fn main(){let x=read(input.db);return {};}", "MS3014", "db");
        Reject("fn main(){let n=1;let x=write(output.db,n);return {};}", "MS3014", "db");
        Reject("int main(){var x=write(output.db,input.missing);return x;}", "MS3020", "input");
        Reject("int main(){var x=read(input.db);return output.db;}", "MS3020", "output");
        Reject("int main(){var x=write(output.db);return x;}", "MS3013", "write");
    }

    private static void Reject(string text, string code, string token)
    {
        var tree = SyntaxTree.ParseText(text);
        var emit = new Compilation(tree).Emit();
        Require(tree.Diagnostics.IsEmpty && emit.Source == null && emit.Graph == null &&
            emit.Diagnostics is [var error] && error.Code == code && text[error.Span.Start..error.Span.End] == token,
            $"Expected only {code} at '{token}' in {text}, got {string.Join(", ", emit.Diagnostics)}");
    }
}
