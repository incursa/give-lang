// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class AdversarialExpressionTests
{
    public static void Test()
    {
        InvalidProjection();
        OperatorPairs();
        EditedBindings();
    }

    // A rejected nested field occupies one slot. Projecting it as the wider
    // inner type used to throw in both Emit and SemanticModel.Create.
    private static void InvalidProjection()
    {
        foreach (string kind in new[] { "record", "shape", "interface" })
        {
            string text = $$"""
                {{kind}} A { int x; int y; }
                record B { A a; }
                int main(){return 1;}
                int F(B b){var v=G(b.a);return v;}
                int G(A a){return a.y;}
                """;
            var tree = SyntaxTree.ParseText(text);
            var model = Reject(tree, "MS3051");
            var field = tree.Root.Types[1].Fields.Single();
            Require(model.Diagnostics.Any(d => d.Code == "MS3051" && d.Span == field.Type.Span),
                "Nested field error missed the invalid type");
        }
    }

    private static void OperatorPairs()
    {
        // Evaluate the tighter pair first, narrowing to int before the next operation.
        // Use the operator position to distinguish faults even when both ops are '/'.
        foreach (var (a, b, c) in new[] { (int.MinValue, -1, 3), (int.MaxValue, 7, -2), (17, 0, 0), (7, 2, 0) })
        foreach (char first in "+-*/%")
        foreach (char second in "+-*/%")
        {
            string text = FormattableString.Invariant(
                $"int main(){{var a={a};var b={b};var c={c};return a/**/{first}b{second}c;}}");
            var emit = Compile(SyntaxTree.ParseText(text));
            int offset = text.IndexOf("/**/", StringComparison.Ordinal) + 4;
            bool rightFirst = (first is '+' or '-') && (second is '*' or '/' or '%');
            int? inner = rightFirst ? Apply(b, second, c) : Apply(a, first, b);
            int? result = inner is null ? null :
                rightFirst ? Apply(a, first, inner.Value) : Apply(inner.Value, second, c);
            Observation expected;
            if (result is int value)
                expected = new(new() { ["result"] = value }, [], [], []);
            else
            {
                bool failedOnRight = inner is null ? rightFirst : !rightFirst;
                var span = new TextSpan(offset + (failedOnRight ? 2 : 0), 1);
                var fault = emit.Graph!.Nodes.Single(n => (n.Op is "div" or "mod") &&
                    emit.Locations[n.Location + "/op"] == span);
                expected = new([], [], [new(fault.Id, "division by zero")], []);
            }
            Check(emit, expected, text);
        }

        static int? Apply(long left, char op, long right) => op switch
        {
            '+' => unchecked((int)(left + right)),
            '-' => unchecked((int)(left - right)),
            '*' => unchecked((int)(left * right)),
            '/' when right != 0 => unchecked((int)(left / right)),
            '%' when right != 0 => (int)(left - left / right * right),
            _ => null
        };
    }

    private static void EditedBindings()
    {
        const string text = """
            /* 🧾 */ type Money(int); type Miles(int);
            shape Bill { Money amount; int qty; }
            record Row { int qty; Money amount; int extra; }
            int main(){
                var __expr0=7; var __field0_qty=3; var other=99;
                var price=Money(__expr0); var input=Row(__field0_qty,price,other);
                var offset=input.qty; var cost=Cost(input);
                return (cost+offset)*2;
            }
            int Cost(Bill input){
                var __field0_amount=value(input.amount); var __choice=2;
                if(input.qty<4){var __yes=__field0_amount*input.qty;return __yes-__choice;}
                else{return __field0_amount/0;}
            }
            """;
        var tree = SyntaxTree.ParseText(text, "bill.msf");
        var initial = Compile(tree);
        var model = SemanticModel.Create(tree);
        Check(initial, new(new() { ["result"] = 44 }, [], [], []), text);
        const string access = "input.qty";
        int use = text.IndexOf(access, StringComparison.Ordinal);
        int helperUse = text.LastIndexOf(access, StringComparison.Ordinal);
        int member = "input.".Length;
        var row = new SymbolInfo("qty", SymbolKind.Field, tree.Root.Types[3].Fields[0].Name.Span);
        var bill = new SymbolInfo("qty", SymbolKind.Field, tree.Root.Types[2].Fields[1].Name.Span);
        Require(model.GetSymbolInfo(use + member) == row && model.GetSymbolInfo(helperUse + member) == bill,
            "Projected field and record field must resolve to separate declarations");

        // The same spelling becomes a resource literal under read. The other
        // occurrence still resolves to a field of the view at its shifted position.
        const string prefix = "read(";
        var read = tree.WithChanges([new(new(use, 0), prefix), new(new(use + access.Length, 0), ")")]);
        var edited = SemanticModel.Create(read);
        int literal = use + prefix.Length;
        var shifted = edited.GetSymbolInfo(helperUse + member + prefix.Length + 1);
        Require(edited.GetSymbolInfo(literal) == null && edited.GetSymbolInfo(literal + member) == null &&
            shifted == bill && model.GetSymbolInfo(use + member) == row, "Stale symbol after wrapping a field in read");
        Check(Compile(read), new(new() { ["result"] = 38 }, [new("main/offset", "qty", "read", 0, null)], [], []),
            read.SourceText.Text);

        foreach (var (from, to, code) in new[]
        {
            ("Money amount", "Miles amount", "MS3058"),
            ("price=Money", "price=Miles", "MS3040"),
            ("__field0_amount/0", "input.amount/0", "MS3040"),
            ("__field0_amount/0", "__yes/0", "MS3023"),
            ("cost+offset", "cost+__expr1", "MS3020"),
            ("cost+offset", "cost+/*🚧*/%offset", "MS2"),
            ("cost+offset", "cost+\ud800offset", "MS1"),
            ("cost+offset", "cost+" + new string('(', 65) + "offset", "MS2001")
        })
        {
            int start = text.IndexOf(from, StringComparison.Ordinal);
            var broken = tree.WithChanges([new(new(start, from.Length), to)]);
            Reject(broken, code);
            Require(broken.Root.Functions is [_, { Name.Text: "Cost" }], "Recovery lost the following declaration");
            var fixedTree = broken.WithChanges([new(new(start, to.Length), from)]);
            Require(fixedTree.ToFullString() == text && Validation.SameGraph(initial.Graph!, Compile(fixedTree).Graph!),
                $"Repair after {code} changed the graph");
        }
    }

    private static SemanticModel Reject(SyntaxTree tree, string code)
    {
        var result = new Compilation(tree).Emit();
        var model = SemanticModel.Create(tree);
        Require(result.Graph == null && result.Source == null && result.Diagnostics.SequenceEqual(model.Diagnostics) &&
            result.Diagnostics.Any(d => d.Code.StartsWith(code, StringComparison.Ordinal)),
            $"Expected {code} in {tree.SourceText.Text}, got {string.Join(", ", result.Diagnostics)}");
        string text = tree.SourceText.Text;
        Require(tree.ToFullString() == text && result.Diagnostics.All(d => d.Span.End <= text.Length),
            "Invalid diagnostic or lossy recovery");
        var owners = new SyntaxNode[text.Length + 1];
        Array.Fill(owners, tree.Root);
        foreach (var node in tree.Root.DescendantNodes())
            Array.Fill(owners, node, node.Span.Start, node.Span.Length);
        for (int i = 0; i <= text.Length; i++)
            if (!ReferenceEquals(owners[i], tree.FindNode(i)) || model.GetSymbolInfo(i) != null)
                throw new InvalidOperationException($"Unexpected node or symbol at {i} after {code}");
        return model;
    }

    private static EmitResult Compile(SyntaxTree tree)
    {
        var result = new Compilation(tree).Emit();
        Require(result.Success, $"Rejected {tree.SourceText.Text} with {string.Join(", ", result.Diagnostics)}");
        Validation.CheckTranslation(result.Source!, result.Graph!);
        return result;
    }

    private static void Check(EmitResult emit, Observation expected, string text)
    {
        Require(Compare.Equal(Reference.Evaluate(emit.Source!, []), expected) &&
            Compare.Equal(Simulator.Execute(emit.Graph!, []).Observation, expected), $"Wrong result for {text}");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
