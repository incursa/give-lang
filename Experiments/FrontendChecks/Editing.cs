// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    private sealed class Inspect : SyntaxVisitor
    {
        private readonly Stack<SyntaxOccurrence> path = new();
        private readonly StringBuilder text = new();
        private readonly List<SyntaxToken> missing = [];
        private readonly List<SyntaxNode> nodes = [];
        private int tokens;

        protected override void EnterNode(SyntaxOccurrence occurrence)
        {
            Check(ReferenceEquals(path.Count == 0 ? null : path.Peek(), occurrence.Parent), "Visitor parent");
            path.Push(occurrence);
            nodes.Add(occurrence.Node);
        }

        protected override void LeaveNode(SyntaxOccurrence occurrence) =>
            Check(ReferenceEquals(path.Pop(), occurrence), "Unbalanced visitor");

        protected override void VisitToken(SyntaxToken token)
        {
            Check(token.Span.Start == text.Length && token.Span.Length == token.Text.Length, "Visitor token position");
            text.Append(token.Text);
            tokens++;
        }

        protected override void VisitTrivia(SyntaxTrivia trivia)
        {
            Check(trivia.Span.Start == text.Length && trivia.Span.Length == trivia.Text.Length, "Visitor trivia position");
            text.Append(trivia.Text);
        }

        protected override void VisitMissingToken(SyntaxToken token)
        {
            Check(token.IsMissing && token.Span.Length == 0 && token.Text.Length == 0, "Recovery event");
            missing.Add(token);
        }

        public static void Verify(SyntaxTree tree)
        {
            var visit = new Inspect();
            visit.Visit(tree);
            for (int i = 0; i <= tree.SourceText.Text.Length; i++)
                Check(ReferenceEquals(tree.FindOccurrence(i).Node, tree.FindNode(i)), "FindOccurrence disagrees with FindNode");
            Check(visit.text.ToString() == tree.SourceText.Text && visit.tokens == tree.Tokens.Length &&
                visit.missing.SequenceEqual(tree.MissingTokens, ReferenceEqualityComparer.Instance) &&
                visit.nodes.SequenceEqual(tree.Root.DescendantNodes().Prepend(tree.Root), ReferenceEqualityComparer.Instance) &&
                visit.path.Count == 0, "Visitor omitted or duplicated source");
        }
    }

    private sealed class Edit(Func<SyntaxToken, string?>? token = null, Func<SyntaxTrivia, string?>? trivia = null,
        Func<SyntaxOccurrence, Expression?>? expression = null) : SyntaxRewriter
    {
        protected override string? RewriteToken(SyntaxToken item) => token?.Invoke(item);
        protected override string? RewriteTrivia(SyntaxTrivia item) => trivia?.Invoke(item);
        protected override Expression? RewriteExpression(SyntaxOccurrence site) => expression?.Invoke(site);
    }

    private static void OccurrencesAndEdits()
    {
        static Expression N(int value) => new GiveSyntax.Number(value);
        static SyntaxOccurrence Site(SyntaxTree tree, Func<SyntaxNode, bool> select) =>
            tree.RootOccurrence.DescendantsAndSelf().Single(s => select(s.Node));
        const string header = "/*𝄞*/namespace Demo;\r\n// heading\n\n";
        const string source = header + "public int main(int n) { return/*🪺*/(n) * 4; }\r// end";
        var parsed = Read(source, "Mixed.gv");
        Check(parsed.Diagnostics.IsEmpty, "Parsed editing fixture");
        Inspect.Verify(parsed);
        var group = Site(parsed, node => node is ParenthesizedExpressionSyntax);
        var same = Site(parsed, node => node is ParenthesizedExpressionSyntax);
        var inner = group.Children().Single();
        var alias = inner.Children().Single();
        Check(group == same && group.GetHashCode() == same.GetHashCode() &&
            group.Parent!.Children().ElementAt(group.Index).Equals(group), "Occurrence path");
        Check(inner != alias && inner.Node.Span == alias.Node.Span &&
            new HashSet<SyntaxOccurrence> { inner, alias, group, same }.Count == 3, "Coextensive nodes");
        Check(!group.Equals(Site(Read(source), n => n is ParenthesizedExpressionSyntax)), "Foreign path");
        Check(ReferenceEquals(parsed, new Edit().Rewrite(parsed)), "No-op discarded snapshot");
        Reject<ArgumentException>(() => parsed.ReplaceExpression(parsed.RootOccurrence, N(4)), "Non-expression");
        Reject<ArgumentException>(() => Read(source).ReplaceExpression(group, N(2)), "Foreign occurrence");

        var sum = new Binary(N(2), Plus, N(3));
        var selected = parsed.ReplaceExpression(parsed.FindOccurrence(alias.Node.Span.Start), sum);
        Check(selected.ToFullString() == source.Replace("(n)", "(2 + 3)"), "Editing the innermost reference");
        var changed = parsed.ReplaceExpression(group, sum);
        Check(changed.ToFullString() == source.Replace("(n)", "(2 + 3)"), "Grouping or trivia lost");
        SameSyntax(changed, Read(changed.ToFullString(), "Mixed.gv"));
        Inspect.Verify(changed);
        Execute(new([changed]), 20);
        Execute(new([parsed]), 28);
        Reject<ArgumentException>(() => changed.ReplaceExpression(same, N(5)), "Stale occurrence");
        var noGap = Read("namespace Demo;public int main(int n){return(n);}");
        var newName = noGap.ReplaceExpression(Site(noGap, n => n is ParenthesizedExpressionSyntax), new Name("n"));
        Check(newName.ToFullString().Contains("return n;"), "Joined keyword and name");
        Execute(new([newName]), 7);
        var negate = Read("namespace Demo;public int main(int n){return -n;}");
        var negated = negate.ReplaceExpression(Site(negate, n => n is ReferenceExpressionSyntax), N(2));
        Check(negated.ToFullString().Contains("return -(2);"), "Unary became signed literal");
        Execute(new([negated]), -2);
        var right = Read("namespace Demo;public int main(int n){return 2147483647+n;}");
        var checkedSum = right.ReplaceExpression(Site(right, n => n is ReferenceExpressionSyntax),
            new Binary(N(1), Minus, N(1)));
        Check(checkedSum.ToFullString().Contains("2147483647+(1 - 1)"), "Checked grouping lost");
        Execute(new([checkedSum]), int.MaxValue);

        var shared = new Call("Value", [new Name("n")]);
        var pair = new Document("Demo", [
            new Function("int", "Value", [new("int", "v")], new Name("v")),
            new Function("int", "Pair", [new("int", "x"), new("int", "y")], new Binary(new Name("x"), Minus, new Name("y"))),
            MainFunction(new Call("Pair", [shared, shared]))]).ToSyntaxTree("Pair.gv");
        Inspect.Verify(pair);
        var sites = pair.RootOccurrence.DescendantsAndSelf()
            .Where(s => s.Node is InvocationSyntax { Name.Text: "Value" }).ToArray();
        Check(sites.Length == 2 && !sites[0].Equals(sites[1]), "Reused invocation collapsed");
        var second = pair.ReplaceExpression(sites[1], new Binary(N(6), Minus, N(1)));
        var slot = Site(pair, n => n is InvocationSyntax { Name.Text: "Pair" }).Children().Last();
        SameSyntax(pair.ReplaceExpression(slot, new Binary(N(6), Minus, N(1))), second);
        Check(second.IsConstructed && second.ToFullString().Contains("Pair(Value(n), 6 - 1)"), "Rebuilt through text");
        SameSyntax(second, Printed(second));
        Execute(new([second]), 2);
        Execute(new([pair]), 0);

        var auto = new Document("Demo", [MainFunction(new Binary(sum, Star, new Unary(Minus, N(4))))]).ToSyntaxTree();
        var regrouped = auto.ReplaceExpression(Site(auto, n => n is ParenthesizedExpressionSyntax { Expression: BinaryExpressionSyntax }), N(5));
        var last = regrouped.ReplaceExpression(Site(regrouped, n => n is IntegerSyntax { Number.Text: "4" }), N(2));
        Check(last.ToFullString().Contains("return 5 * -(2);"), "Inserted groups changed the target slot");
        SameSyntax(last, Printed(last));
        var both = new Edit(expression: s => s.Node is IntegerSyntax ? N(3) : null).Rewrite(last);
        Check(both.IsConstructed && both.ToFullString().Contains("return 3 * -(3);"), "Simultaneous edits");
        var outer = new Edit(expression: s => s.Node switch
        {
            BinaryExpressionSyntax => N(12),
            IntegerSyntax => throw new Exception("Visited a replaced child"),
            _ => null
        }).Rewrite(both);
        Check(outer.ToFullString().Contains("return 12;"), "Outer replacement");

        var edited = new Edit(t => t.Text == "n" ? "input" : null,
            tr => tr.Text == "// heading" ? "// updated 🌎" : null).Rewrite(parsed);
        Check(edited.ToFullString() == source.Replace("// heading", "// updated 🌎")
            .Replace("int n", "int input").Replace("(n)", "(input)"), "Lexical rewrite");
        Inspect.Verify(edited);
        Execute(new([edited]), 28);
        Reject<ArgumentException>(() => new Edit(t => t.Text == "n" ? "x y" : null).Rewrite(parsed), "Token injection");
        Reject<ArgumentException>(() => new Edit(t => t.Text == "n" ? "return" : null).Rewrite(parsed), "Keyword injection");
        Reject<ArgumentException>(() => new Edit(trivia: t => t.Kind == TriviaKind.Whitespace ? "" : null).Rewrite(parsed), "Joined tokens");
        Reject<ArgumentException>(() => new Edit(trivia: t => t.Kind == TriviaKind.LineComment ? "abc" : null).Rewrite(parsed), "Trivia injection");
        Reject<OperationCanceledException>(() => new Inspect().Visit(parsed, new(true)), "Canceled traversal");
        using var stop = new CancellationTokenSource();
        Reject<OperationCanceledException>(() => new Edit(token: t => { stop.Cancel(); return "a"; })
            .Rewrite(parsed, stop.Token), "Partial rewrite after cancellation");
        Check(parsed.ToFullString() == source, "Changed the original");

        const string broken = "namespace Demo;\r\nimport Give.Console;\n// 𝄞\r\npublic int main(int n){return F(n, ;}\r\n//tail";
        var damaged = Read(broken);
        Check(!damaged.Diagnostics.IsEmpty && !damaged.MissingTokens.IsEmpty && damaged.ImportsConsole &&
            damaged.Namespace == "Demo" && damaged.Imports.SequenceEqual(["Give.Console"]), "Recovery fixture");
        var lexical = Read(broken.Replace("F(n, ", "?"));
        Check(!lexical.Diagnostics.IsEmpty && lexical.Namespace == "Demo" && lexical.ImportsConsole &&
            new GiveCompilation([lexical]).Package == null, "Body errors lost header or allowed binding");
        Check(Read(broken.Replace("Demo;", "Demo. ;")).Namespace == null, "Invented a malformed header");
        Reject<ArgumentOutOfRangeException>(() => damaged.FindOccurrence(-1), "Negative position");
        Reject<ArgumentOutOfRangeException>(() => damaged.FindOccurrence(broken.Length + 1), "Past EOF");
        Inspect.Verify(damaged);
        var moved = new Edit(trivia: t => t.Text == "// 𝄞" ? "// 🎼🎵" : null).Rewrite(damaged);
        SameSyntax(moved, Read(broken.Replace("// 𝄞", "// 🎼🎵")));
        Inspect.Verify(moved);
        var repair = moved.WithChanges([new(new(moved.ToFullString().IndexOf("F(n, ", StringComparison.Ordinal), 5), "n")]);
        SameSyntax(repair, Read(broken.Replace("// 𝄞", "// 🎼🎵").Replace("F(n, ", "n")));
        Check(repair.Diagnostics.IsEmpty && damaged.ToFullString() == broken, "Repair changed old tree");
        Inspect.Verify(Read("namespace Fragment; /* unfinished 🐦"));
        Inspect.Verify(SyntaxTree.ParseText("fn a(){/* 🐦 */ let x=?;return{a=};}"));
        Inspect.Verify(SyntaxTree.ParseText(""));
        var legacy = SyntaxTree.ParseText("int main(){return 1;}");
        Reject<ArgumentException>(() => legacy.ReplaceExpression(Site(legacy, node => node is IntegerSyntax), N(2)),
            "Applied Give-only syntax to a legacy tree");
        Reject<ArgumentException>(() => new Edit(t => t.Kind == EndOfFile ? "x" : null).Rewrite(parsed), "Changed EOF");
        Reject<ArgumentException>(() => parsed.ReplaceExpression(group, new Name("x; return 1")), "Expression injection");
        Check(parsed.ToFullString() == source && pair.ToFullString().Contains("Pair(Value(n), Value(n))"),
            "An unsuccessful edit changed a snapshot");
    }
}
