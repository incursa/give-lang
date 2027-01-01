// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class RecoveryTests
{
    private const string Next = "int next(int z){return z;}";
    private const string Gap = "\r\n// following declaration\r\n";

    public static void Test()
    {
        PartialDeclarations();
        BrokenCalls();
        ReturnsAndBlocks();
        Aggregates();
        LexicalRecovery();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Recovery: {message}");
    }

    private static SyntaxTree Broken(string text)
    {
        var tree = SyntaxTree.ParseText(text);
        Require(!tree.Diagnostics.IsEmpty && !new Compilation(tree).Emit().Success, "malformed input accepted");
        Require(tree.ToFullString() == text && tree.FindToken(text.Length).Kind == EndOfFile, "source tape changed");
        Require(tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= text.Length &&
            t.Text.Length == 0 && t.LeadingTrivia.IsEmpty), "invalid insertion");
        foreach (var parent in tree.Root.DescendantNodes().Prepend(tree.Root))
        {
            int end = parent.Span.Start;
            foreach (var child in parent.ChildNodes())
            {
                Require(child.Span.Start >= end && child.Span.End <= parent.Span.End, "unordered recovery spans");
                end = child.Span.End;
            }
        }
        return tree;
    }

    private static void PartialDeclarations()
    {
        foreach (string complete in new[]
        {
            "int half(int value){var x=Compute(value,value);return x+value;}",
            "serial int half(int n){if(n<1){return check(n);}else{var y=1;return y;}}",
            "fn half(x,y){let z=call f(x,y);serial p{let n=check(z.ok);}return{v=z.right};}",
            "int half(int n){var a=1;var b=read(db);var c=(n+b)*a;return c;}"
        })
        {
            // Start after the name. A lone 'serial' can legally modify the following function.
            int named = complete.IndexOf("half", StringComparison.Ordinal) + "half".Length;
            for (int i = named; i < complete.Length; i++)
            {
                string prefix = complete[..i];
                var tree = Broken(prefix + Gap + Next);
                Require(tree.Root.Functions[0].Name.Text == "half", $"lost partial header at {prefix}");
                var next = tree.Root.Functions[^1];
                Require(next.Name.Text == "next" && next.ScalarReturn?.Name.Text == "z" &&
                    next.Span.End == tree.SourceText.Text.Length, "lost following function");
                Require(tree.Diagnostics.All(d => d.Span.End <= i) && tree.MissingTokens.All(t => t.Span.End <= i),
                    $"error crossed into following declaration at {prefix}");
            }
        }

        var modifier = SyntaxTree.ParseText("serial" + Gap + Next);
        Require(modifier.Diagnostics.IsEmpty && modifier.Root.Functions is [{ SerialKeyword.Kind: Serial }],
            "a line break split a valid serial declaration");

        var header = Broken("serial int half");
        Require(header.Root.Functions is [{ Name.Text: "half", SerialKeyword.Kind: Serial }] &&
            header.MissingTokens[0].Kind == OpenParen, "incomplete typed header");
        var repaired = header.WithChanges([new(new(header.SourceText.Text.Length, 0), "(){return 1;}")]);
        Require(repaired.Diagnostics.IsEmpty && !header.Diagnostics.IsEmpty, "repair changed original snapshot");
    }

    private static void BrokenCalls()
    {
        foreach (string call in new[] { "F(a)", "F(a,b)", "F(a.field)", "read(db)", "fail()" })
        {
            const string start = "int main(){var a=1;var x ";
            var tree = Broken(start + call + ";var kept=2;return kept;}" + Next);
            Require(tree.Root.Functions is [{ Body: [_, LetSyntax { Name.Text: "x", Expression: InvocationSyntax },
                LetSyntax { Name.Text: "kept" }] }, { Name.Text: "next" }], "invented a function after missing '='");
            Require(tree.MissingTokens is [{ Kind: Equal }] && tree.Diagnostics.Single().Span == new TextSpan(start.Length, 0),
                "missing assignment repair");
        }

        var dangling = Broken("int broken(){var" + Gap + Next);
        Require(dangling.Root.Functions[^1].Name.Text == "next", "dangling binding consumed a declaration");
        var invalid = Broken("int f(){var x=F(%,*,/);return x;}");
        Require(invalid.Diagnostics.Length == 3 && invalid.Diagnostics.All(d => d.Code == "MS2005") &&
            invalid.MissingTokens.IsEmpty, "invalid argument also diagnosed as empty");
        const string open = "int f(){var x=F(a,";
        foreach (var newline in new[] { "\r\n", "\n", "\r", " /*first\nsecond*/ " })
        {
            var tree = Broken(open + newline + "var kept=1;return kept;}");
            Require(tree.Diagnostics.Single().Span == new TextSpan(open.Length, 0) &&
                tree.MissingTokens.Select(t => t.Kind).SequenceEqual([Identifier, CloseParen, Semicolon]) &&
                tree.Root.Functions.Single().Body[^1].Name.Text == "kept", "unfinished argument consumed next line");
        }
        var partial = Broken(open + "\nvar kept");
        Require(partial.Root.Functions.Single().Body[^1].Name.Text == "kept", "lost pending binding name");
    }

    private static void ReturnsAndBlocks()
    {
        const string prefix = "int f(){return";
        var empty = Broken(prefix + Gap + Next);
        Require(empty.Root.Functions[0].ScalarReturn is { Name.IsMissing: true } &&
            empty.Root.Functions[0].Span.End == prefix.Length &&
            ReferenceEquals(empty.FindNode(prefix.Length + 1), empty.Root), "following trivia inside missing return");
        var resumed = Broken(prefix + "\nvar kept=1;return kept;}");
        Require(resumed.Root.Functions.Single() is { Body: [LetSyntax { Name.Text: "kept" }],
            ScalarReturn.Name.Text: "kept" } && resumed.Diagnostics.Length == 1, "lost body after stray return");

        const string block = "int f(int n){serial s{var v=1;";
        var missing = Broken(block + "\nif(n){return v;}else{return 0;}}");
        Require(missing.MissingTokens is [{ Kind: CloseBrace }] &&
            missing.Root.Functions.Single().ConditionalReturn?.Then.Reference?.Name.Text == "v", "lost terminal choice");
        var arm = Broken("int f(int n){if(n){return F(n\nelse{return 0;}}" + Gap + Next);
        Require(arm.Diagnostics.Length == 1 && arm.Root.Functions[0].ConditionalReturn?.Else.Expression is IntegerSyntax &&
            arm.Root.Functions[1].Name.Text == "next", "lost alternate arm after unfinished call");
    }

    private static void Aggregates()
    {
        const string intact = "record Kept implements I {int field;}";
        foreach (string prefix in new[] { "type T(", "record R implements I", "interface I {int", "shape S {int x;" })
        {
            var tree = Broken(prefix + Gap + intact + Gap + Next);
            Require(tree.Root.Types is [_, { Name.Text: "Kept", Fields: [{ Name.Text: "field" }] }] &&
                tree.Root.Functions.Single().Name.Text == "next" && tree.Diagnostics.All(d => d.Span.End <= prefix.Length),
                "damaged aggregate swallowed a later declaration");
        }
    }

    private static void LexicalRecovery()
    {
        const string source = "int f(){var x=F(\ud800😀\nreturn 1;}" + Gap + Next;
        var tree = Broken(source);
        Require(tree.Tokens.Where(t => t.Kind == Bad).Select(t => t.Span.Length).SequenceEqual([1, 2]) &&
            tree.Diagnostics.Count(d => d.Code == "MS1001") == 2 && tree.Root.Functions[^1].Name.Text == "next",
            "bad input changed UTF-16 boundaries");
        const string comment = "int f(){return 1; /* unfinished" + Gap + Next;
        var open = Broken(comment);
        Require(open.Diagnostics.Any(d => d.Code == "MS1002") && open.Root.Functions.Length == 1 &&
            open.MissingTokens.Single().Span.Start == comment.Length, "comment text parsed as code or EOF moved");
        var closed = open.WithChanges([new(new(comment.IndexOf(Gap, StringComparison.Ordinal), 0), "*/}")]);
        Require(closed.Diagnostics.IsEmpty && closed.Root.Functions[^1].Name.Text == "next", "comment repair");
    }
}
