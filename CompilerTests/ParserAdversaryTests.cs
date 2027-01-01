// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;

namespace Monad;

/// <summary>Parser-only oracles. The generated fragments need not type-check.
/// Set MONADSHARP_STRESS=1 for longer lists and all four-operator chains.</summary>
internal static class ParserAdversaryTests
{
    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        var lists = Lists(stress ? 10 : 6);
        int expressions = Expressions(stress ? 4 : 3) + Expressions(stress ? 3 : 2, calls: true);
        int headers = ContextualHeaders();
        Console.WriteLine($"PASS parser adversary: {headers} contextual headers, {expressions} expressions, " +
            $"{lists.Accepted} valid and {lists.Rejected} malformed lists");
    }

    // In "record record implements implements", only the first and third words
    // are keywords. The other two are independently chosen declaration names.
    private static int ContextualHeaders()
    {
        int count = 0;
        string[] names = ["implements", "record", "interface", "shape", "R"];
        foreach (string contract in names)
        foreach (string name in names)
        foreach (string gap in new[] { " ", "/*🧩*/\r\n" })
        foreach (bool multiple in new[] { false, true })
        {
            if (contract == name) continue;
            string prefix = $"interface {contract}{{int x;}}" + (multiple ? "interface I{int x;}" : "");
            string header = string.Join(gap, "record", name, "implements", contract);
            string declaration = header + (multiple ? ",I" : "") + "{int x;}";
            string text = prefix + declaration + "int main(){return 0;}";
            var root = Clean(text);
            var aggregate = root.Types[^1];
            Require(root.Types.Length == (multiple ? 3 : 2) && root.Functions is [{ Name.Text: "main" }] &&
                root.Types[0].Kind == DeclarationKind.Interface && root.Types[0].Name.Text == contract &&
                aggregate.Kind == DeclarationKind.Record && aggregate.Name.Text == name &&
                aggregate.Span == new TextSpan(prefix.Length, declaration.Length) &&
                aggregate.Name.Span.Start == prefix.Length + "record".Length + gap.Length &&
                aggregate.Interfaces.Length == (multiple ? 2 : 1) && aggregate.Interfaces[0].Text == contract &&
                aggregate.Interfaces[0].Span.Start == prefix.Length + header.Length - contract.Length &&
                (!multiple || aggregate.Interfaces[1].Text == "I") &&
                aggregate.Fields is [{ Type.Text: "int", Name.Text: "x" }], text, "aggregate header");
            count++;
        }
        return count;
    }

    // Generate every short sequence of whole items and commas. Valid lists
    // alternate, starting and ending with an item. Only implements needs one.
    private static (int Accepted, int Rejected) Lists(int width)
    {
        int accepted = 0, rejected = 0;
        for (int length = 0; length <= width; length++)
        for (int bits = 0; bits < 1 << length; bits++)
        {
            var names = new List<string>();
            var tokens = new string[length];
            bool valid = length == 0 || length % 2 == 1;
            for (int i = 0; i < length; i++)
            {
                bool comma = (bits & (1 << i)) != 0;
                valid &= comma == (i % 2 == 1);
                if (!comma) names.Add($"p{i}");
                tokens[i] = comma ? "," : names[^1];
            }
            string Render(Func<string, string> item) => string.Join(" /*,*/ ",
                tokens.Select(token => token == "," ? token : item(token)));

            string plain = Render(n => n);
            Check($"fn f({plain}){{return{{}};}}", root => root.Functions.Single().Parameters.Select(t => t.Text));
            Check($"int f({Render(n => "int " + n)}){{return 0;}}",
                root => root.Functions.Single().Parameters.Select(t => t.Text));
            Check($"fn f(){{return{{{Render(n => n + "=x.y")}}};}}",
                root => root.Functions.Single().Returns.Select(p => p.Name.Text));
            Check($"fn f(){{let x=call g({Render(n => "a." + n)});return{{}};}}",
                root => ((InvocationSyntax)((LetSyntax)root.Functions.Single().Body.Single()).Expression)
                    .Arguments.Select(a => a.Port!.Text));
            Check($"record R implements {plain}{{int x;}}int f(){{return 0;}}",
                root => root.Types.Single().Interfaces.Select(t => t.Text), nonempty: true);

            void Check(string text, Func<CompilationUnitSyntax, IEnumerable<string>> read, bool nonempty = false)
            {
                var tree = SyntaxTree.ParseText(text);
                if (valid && (!nonempty || length > 0))
                {
                    Require(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty &&
                        read(tree.Root).SequenceEqual(names), text, "list shape or item order");
                    accepted++;
                }
                else
                {
                    Require(tree.Diagnostics.Any(d => d.Code.StartsWith("MS2", StringComparison.Ordinal)),
                        text, "accepted malformed list");
                    rejected++;
                }
            }
        }
        return (accepted, rejected);
    }

    // A binary tree rooted at the rightmost weakest ungrouped operator is
    // left-associative. Check that tree directly, including the exact positions
    // of repeated operators. Neither arithmetic evaluation nor lexing is the oracle.
    private static int Expressions(int operatorCount, bool calls = false)
    {
        const string operators = "+-*/%";
        string[] terms = calls ? ["F(p.x)", "-2", "G()", "H(F(x)+1)"] : ["p.x", "-2", "var", "0", "p.x"];
        int count = 0;
        int combinations = 1;
        for (int i = 0; i < operatorCount; i++) combinations *= operators.Length;
        for (int code = 0; code < combinations; code++)
        {
            var ops = new char[operatorCount];
            int digits = code;
            for (int i = 0; i < ops.Length; i++, digits /= operators.Length)
                ops[i] = operators[digits % operators.Length];

            // (-1,-1) denotes no group. Exercise each possible single interval,
            // including redundant grouping around just one operand.
            for (int open = -1; open <= operatorCount; open++)
            for (int close = open; close <= (open < 0 ? -1 : operatorCount); close++)
            {
                var text = new StringBuilder();
                var starts = new int[operatorCount + 1];
                var positions = new int[operatorCount];
                for (int i = 0; i <= operatorCount; i++)
                {
                    if (i == open) text.Append('(');
                    starts[i] = text.Length;
                    text.Append(terms[i]);
                    if (i == close) text.Append(')');
                    if (i == operatorCount) break;
                    text.Append("/*🧮*/");
                    positions[i] = text.Length;
                    text.Append(ops[i]).Append("\r\n");
                }
                string expression = text.ToString();
                const string prefix = "int f(){var a=";
                const string then = ";if(a){return ";
                const string alternate = ";}else{return ";
                const string suffix = ";}}int g(){return ";
                string source = prefix + expression + then + expression + alternate + expression +
                    suffix + expression + ";}";
                var root = Clean(source);
                if (root.Functions is not [
                    { Body: [LetSyntax binding], ConditionalReturn: { Then.Expression: { } yes, Else.Expression: { } no } },
                    { ReturnExpression: { } result }])
                    throw new InvalidOperationException($"Parser lost an expression site: {source}");

                int offset = prefix.Length;
                Visit(binding.Expression, 0, operatorCount, open >= 0);
                offset += expression.Length + then.Length;
                Visit(yes, 0, operatorCount, open >= 0);
                offset += expression.Length + alternate.Length;
                Visit(no, 0, operatorCount, open >= 0);
                offset += expression.Length + suffix.Length;
                Visit(result, 0, operatorCount, open >= 0);
                count += 4;

                void Visit(ExpressionSyntax node, int lo, int hi, bool grouped)
                {
                    int start = offset + starts[lo] - (grouped && lo == open ? 1 : 0);
                    int end = offset + starts[hi] + terms[hi].Length + (grouped && hi == close ? 1 : 0);
                    Require(node.Span == TextSpan.FromBounds(start, end), source, "expression span");
                    if (grouped && lo == open && hi == close)
                    {
                        Require(node is ParenthesizedExpressionSyntax, source, "group");
                        Visit(((ParenthesizedExpressionSyntax)node).Expression, lo, hi, false);
                        return;
                    }
                    if (lo == hi)
                    {
                        bool matches = terms[lo] switch
                        {
                            "F(p.x)" => node is InvocationSyntax { Name.Text: "F",
                                Arguments: [ReferenceSyntax { Name.Text: "p", Port.Text: "x" }] },
                            "G()" => node is InvocationSyntax { Name.Text: "G", Arguments: [] },
                            "H(F(x)+1)" => node is InvocationSyntax { Name.Text: "H", Arguments:
                                [ComputedArgumentSyntax { Expression: BinaryExpressionSyntax
                                    { Left: InvocationSyntax { Name.Text: "F" }, Operator.Text: "+", Right: IntegerSyntax } }] },
                            "p.x" => node is ReferenceExpressionSyntax
                                { Reference: { Name.Text: "p", Port.Text: "x" } },
                            "var" => node is ReferenceExpressionSyntax
                                { Reference: { Name.Text: "var", Port: null } },
                            "-2" => node is IntegerSyntax { Minus.Text: "-", Number.Text: "2" },
                            "0" => node is IntegerSyntax { Minus: null, Number.Text: "0" },
                            _ => false
                        };
                        Require(matches, source, "operand");
                        return;
                    }

                    int split = -1;
                    for (int i = hi - 1; i >= lo; i--)
                    {
                        if (grouped && i >= open && i < close) continue;
                        if (split < 0) split = i;
                        if (ops[i] is '+' or '-') { split = i; break; }
                    }
                    if (node is not BinaryExpressionSyntax pair ||
                        pair.Operator.Span != new TextSpan(offset + positions[split], 1) ||
                        pair.Operator.Text != ops[split].ToString())
                        throw new InvalidOperationException($"Parser expected binary root at {offset + positions[split]}: {source}");
                    Visit(pair.Left, lo, split, grouped && close <= split);
                    Visit(pair.Right, split + 1, hi, grouped && open > split);
                }
            }
        }
        return count;
    }

    private static CompilationUnitSyntax Clean(string text)
    {
        var tree = SyntaxTree.ParseText(text);
        if (!tree.Diagnostics.IsEmpty || !tree.MissingTokens.IsEmpty)
            throw new InvalidOperationException($"Parser rejected {text} with {tree.Diagnostics.FirstOrDefault()}");
        return tree.Root;
    }

    private static void Require(bool condition, string text, string check)
    {
        if (!condition) throw new InvalidOperationException($"Parser adversary {check}: {text}");
    }
}
