// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

/// <summary>Parser-only edit and depth oracles. MONADSHARP_STRESS=1 adds all
/// contiguous token deletions in the seeds and increases nesting to 16,384.</summary>
internal static class ParserBoundaryTests
{
    private const string Gap = "\r\n/* next 😀 */\r\n";
    private const string Next = "serial int next(int z){return z.field;}";
    private const string Tail = Gap + Next;

    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        DeepSyntaxTests.Test(stress ? 16384 : 2048);
        int edits = ChoiceEdits();
        int limits = Limits(stress ? 16384 : 1024);
        int damaged = Damage(stress);
        RecoveryControls();
        const string nested = "int F(int n){if(n){return 1;}else{if(n){return 2;}else{return 3;}}}";
        var parsed = SyntaxTree.ParseText(nested);
        Require(parsed.Diagnostics.IsEmpty && parsed.Root.Functions[0].ConditionalReturn?.Else.ConditionalReturn
            is { Then.Expression: IntegerSyntax { Number.Text: "2" } }, "nested return tree");
        foreach (int levels in new[] {128, 129, stress ? 16384 : 1024})
        {
            foreach (bool braced in new[] {false, true})
            {
                string prefix = "int F(int n){" + string.Concat(Enumerable.Repeat(
                    braced ? "if(n){return n;}else{" : "if(n){return n;}else ", levels)) +
                    (braced ? "return 0;" + new string('}', levels) : "{return 0;}") + "}";
                var deep = SyntaxTree.ParseText(prefix + Tail);
                Isolated(deep, prefix);
                Require(deep.Diagnostics.IsEmpty &&
                    deep.Root.DescendantNodes().OfType<ConditionalReturnSyntax>().Count() == levels,
                    $"terminal depth {levels}, braced={braced}");
            }
        }
        Console.WriteLine($"PASS parser boundaries: {edits} choice edits, {limits} depth cases, {damaged} mutation cases");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException($"Parser boundaries: {message}");
    }

    // An explicit modifier keeps a dangling 'serial' in the edited prefix from
    // becoming a legal part of the sentinel. Check the field and trivia owners too.
    private static void Isolated(SyntaxTree tree, string prefix)
    {
        int start = prefix.Length + Gap.Length;
        var functions = tree.Root.Functions;
        Require(tree.ToFullString() == prefix + Tail &&
            functions is [.., { SerialKeyword: not null, ReturnType.Text: "int", Name.Text: "next",
                ParameterTypes: [{ Text: "int" }], Parameters: [{ Text: "z" }], Body.IsEmpty: true,
                ScalarReturn: { Name.Text: "z", Port.Text: "field" } }] &&
            functions[^1].Span == new TextSpan(start, Next.Length) &&
            ReferenceEquals(tree.FindNode(prefix.Length), tree.Root) &&
            ReferenceEquals(tree.FindNode(start + Next.IndexOf("field", StringComparison.Ordinal)), functions[^1].ScalarReturn) &&
            tree.Diagnostics.All(d => d.Span.End <= prefix.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.End <= prefix.Length),
            $"recovery crossed a declaration after {prefix[..Math.Min(prefix.Length, 120)]}");
    }

    private static int ChoiceEdits()
    {
        const string head = "int f(int n){if ";
        const string marker = "/*😀*/";
        int count = 0;
        foreach (string condition in new[] { "n", "n.p", "n<0", "n.p<m.q" })
        foreach (string binding in new[] { "", "var value=n;" })
        {
            string clean = head + "(" + condition + "){" + binding + "return 1;}else{return 0;}}";
            var original = SyntaxTree.ParseText(clean + Tail);
            Require(original.Diagnostics.IsEmpty, "choice seed");
            string broken = clean.Remove(head.Length, 1);
            var cut = original.WithChanges([new(new(head.Length, 1), "")]);
            Isolated(cut, broken);
            Require(cut.Diagnostics is [{ Code: "MS2001" }] &&
                cut.MissingTokens is [{ Kind: TokenKind.OpenParen } token] && token.Span.Start == head.Length &&
                cut.Root.Functions[0].ConditionalReturn is { Then.Expression: IntegerSyntax { Number.Text: "1" },
                    Else.Expression: IntegerSyntax { Number.Text: "0" } } choice &&
                choice.Then.Body.Length == (binding.Length == 0 ? 0 : 1) &&
                choice.Condition.Span == new TextSpan(head.Length, condition.Length),
                $"lost return arms after deleting '(' before {condition}");
            var marked = cut.WithChanges([new(new(head.Length, 0), marker)]);
            Isolated(marked, broken.Insert(head.Length, marker));
            Require(marked.MissingTokens is [{ Kind: TokenKind.OpenParen } missing] &&
                missing.Span.Start == head.Length + marker.Length, "shifted insertion");
            var fixedTree = marked.WithChanges([new(new(head.Length, marker.Length), "(")]);
            Isolated(fixedTree, clean);
            Require(fixedTree.Diagnostics.IsEmpty && cut.ToFullString() == broken + Tail &&
                original.ToFullString() == clean + Tail, "mutable snapshot or failed choice repair");
            count += 3;
        }
        return count;
    }

    private static void RecoveryControls()
    {
        // These deletions leave a named region and a second aggregate respectively.
        const string named = "int f(int n){if route n){var x=n;}return n;}";
        var tree = SyntaxTree.ParseText(named + Tail);
        Isolated(tree, named);
        Require(tree.MissingTokens is [{ Kind: TokenKind.OpenParen }] &&
            tree.Root.Functions[0] is { Body: [IfSyntax { Name.Text: "route", Condition.Name.Text: "n" }],
                ConditionalReturn: null, ScalarReturn.Name.Text: "n" }, "named region became a terminal choice");

        const string incomplete = "record";
        const string intact = "record implements implements I{int x;}";
        var types = SyntaxTree.ParseText(incomplete + Gap + intact + Tail);
        Isolated(types, incomplete + Gap + intact);
        Require(types.Root.Types is [{ Name.IsMissing: true },
                { Name.Text: "implements", Interfaces: [{ Text: "I" }], Fields: [{ Name.Text: "x" }] }] &&
            types.Diagnostics is [{ Code: "MS2001" } d] && d.Span.Start == incomplete.Length,
            "damaged declaration captured a contextual header");
    }

    private static int Limits(int deep)
    {
        int count = 0;
        // Preserve the innermost declaration as well as the following siblings.
        foreach (bool arm in new[] { false, true })
        foreach (int depth in new[] { 127, 128, 129, deep })
        {
            const string open = "par p{";
            string head = "int f(int x){" + (arm ? "if(x){" : "");
            string nested = head + string.Concat(Enumerable.Repeat(open, depth));
            string prefix = nested + "var inner=1;" + new string('}', depth) + "var kept=2;return kept;}" +
                (arm ? "else{return 0;}}" : "");
            var tree = SyntaxTree.ParseText(prefix + Tail);
            Isolated(tree, prefix);
            var f = tree.Root.Functions[0];
            Require(tree.Diagnostics.IsEmpty &&
                (arm ? f.ConditionalReturn!.Then.Body : f.Body) is [RegionSyntax, LetSyntax { Name.Text: "kept" }] &&
                f.DescendantNodes().OfType<RegionSyntax>().Count() == depth &&
                f.DescendantNodes().OfType<LetSyntax>().Select(l => l.Name.Text).SequenceEqual(["inner", "kept"]),
                $"nested block at {depth}, arm={arm}");
            var truncated = tree.WithChanges([new(TextSpan.FromBounds(nested.Length, prefix.Length), "")]);
            Isolated(truncated, nested);
            Require(!truncated.Diagnostics.IsEmpty, "missing closers accepted");
            count += 2;
        }

        // Vary the split across the former combined operator and grouping limit.
        foreach (int size in new[] { 64, 65 })
        for (int groups = 0; groups <= size; groups++)
        {
            string expr = new string('(', groups) + "x" + string.Concat(Enumerable.Repeat("+1", size - groups))
                + new string(')', groups);
            string prefix = "int f(int x){var a=" + expr + ";var kept=1;return kept;}";
            var tree = SyntaxTree.ParseText(prefix + Tail);
            Isolated(tree, prefix);
            Require(tree.Diagnostics.IsEmpty &&
                tree.Root.Functions[0].Body is [LetSyntax, LetSyntax { Name.Text: "kept" }] &&
                tree.Root.DescendantNodes().Count(n => n is ParenthesizedExpressionSyntax or BinaryExpressionSyntax) == size,
                $"arithmetic size {size} split at {groups}");
            count++;
        }
        return count;
    }

    private static int Damage(bool stress)
    {
        string[] seeds =
        [
            "record R implements I,J {int a;int b;} int f(R p){return p.a+p.b;}",
            "type Id(int);serial Id f(Id i){var x=G(i);return x;}",
            "int f(int n){var x=F(n)+1;return (G(F(x)-2)+H())*I(n);}",
            "int f(int n){var x=if(n){F(n)}else{0};return G(if(x){x}else{1});}",
            "int f(int n){return if(n){if(n<2){n}else{2}}else{0};}",
            "int f(int n){if((F(n)+1)<G(n*2)){return n;}else{return 2;}}",
            "int f(int n){if named(F(n)+1<2){var x=n;}return 0;}",
            "int f(int a,int b){if(a<b){var x=F(a,b);return x+1;}else{return G(b);}}",
            "fn f(x,y){let z=call g(x,y);if p(x){serial s{let a=check(z.ok);}}else{}return{v=z.right};}"
        ];
        string[] replacements = stress
            ? ["@", "\ud800", ")", "{", "return", "var", "if", "serial", ".", "=", ","]
            : ["@", ")"];
        int count = 0;
        foreach (var seed in seeds)
        {
            var original = SyntaxTree.ParseText(seed + Tail);
            Require(original.Diagnostics.IsEmpty, "invalid damage seed");
            var tokens = Lexer.Lex(seed).Tokens;
            for (int i = 0; i < tokens.Length - 1; i++)
            {
                var token = tokens[i];
                int start = token.Span.Start;
                // The normal suite deletes each token alone and every suffix.
                for (int j = i; j < tokens.Length - 1; j++)
                {
                    if (!stress && j != i && j != tokens.Length - 2) continue;
                    var span = TextSpan.FromBounds(start, tokens[j].Span.End);
                    Check(original.WithChanges([new(span, "")]), seed.Remove(start, span.Length));
                }
                foreach (string replacement in replacements)
                {
                    if (replacement == token.Text) continue;
                    string text = seed.Remove(start, token.Span.Length).Insert(start, replacement);
                    Check(original.WithChanges([new(token.Span, replacement)]), text);
                }
            }
        }
        return count;

        void Check(SyntaxTree tree, string prefix)
        {
            Isolated(tree, prefix);
            foreach (var parent in tree.Root.DescendantNodes().Prepend(tree.Root))
            {
                int end = parent.Span.Start;
                foreach (var child in parent.ChildNodes())
                {
                    Require(end <= child.Span.Start && child.Span.End <= parent.Span.End,
                        $"unordered child after {prefix}");
                    end = child.Span.End;
                }
            }
            count++;
        }
    }
}
