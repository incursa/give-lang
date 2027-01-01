// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GivePostfixRecoveryTests
{
    private const string Header = "record Box<T>{T item;} T Id<T>(T x){return x;} ";
    private const string Gap = " // unfinished 🌻\r\n/* next */ ";

    public static void Test()
    {
        foreach (string fragment in new[]
        {
            "F(n,", "n.Method(\n n,", "F(n.", "F(n[0].", "F(n[", "F(n[1..",
            "F(Id<int>(", "F(Id<int>(n +", "F(\n(int i)=>", "F(n:,", "F(\"key:value\","
        })
        {
            string broken = Header + "int Bad(int n){return " + fragment;
            foreach (string declaration in new[]
            {
                "int Kept(int x){return x;}", "T Kept<T>(T x){return x;}",
                "int[] Kept(int[] x){return x;}", "Box<int> Kept(Box<int> x){return x;}",
                "is Kept<T>(T x){return x;}", "const int Kept = 7;"
            })
            {
                var tree = Recover(broken, declaration);
                var kept = tree.Root.Functions[^1];
                Require(kept.Name.Text == "Kept" && Slice(tree, kept) == declaration, tree.SourceText.Text);
            }
            foreach (string type in new[]
            {
                "record Kept {int value;}", "record Kept<T> {T value;}",
                "static class Kept {int Echo(int x){return x;}}"
            })
            {
                var tree = Recover(broken, type);
                Require(Slice(tree, tree.Root.Types[^1]) == type, tree.SourceText.Text);
            }
        }

        var scoped = Recover("namespace Api; public int Bad(int n){return F(n.Method(\n n,",
            "public int[] Kept(int[] x){return x;}");
        Require(scoped.Root.Functions[^1].Name.Text == "Kept", "Lost public declaration");
        var aggregate = Recover("namespace Api; public int Bad(int n){return F(n[0].",
            "public record Kept {int x;}");
        Require(aggregate.Root.Types is [{ Name.Text: "Kept" }], "Lost public record");
        const string local = "int f(int x){var v=F(x[0].Read(\n x,";
        foreach (string statement in new[] { "int kept = 7;", "var kept = 7;", "x = 7;" })
        {
            var tree = Recover(local, statement + " return x;}");
            Require(tree.Root.DescendantNodes().OfType<StatementSyntax>().Any(s => Slice(tree, s) == statement),
                $"Lost statement {statement}");
        }
        Controls();
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static string Slice(SyntaxTree tree, SyntaxNode node) =>
        tree.SourceText.Text[node.Span.Start..node.Span.End];

    private static SyntaxTree Recover(string prefix, string tail)
    {
        string text = prefix + Gap + tail;
        var tree = SyntaxTree.ParseGiveText(new(text));
        Require(tree.ToFullString() == text && tree.Diagnostics.Any(d => d.Code.StartsWith("MS2", StringComparison.Ordinal)),
            $"Missing parser diagnostic or changed tape in {text}");
        Require(tree.Diagnostics.All(d => d.Span.End <= prefix.Length) &&
            !tree.MissingTokens.IsEmpty && tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 &&
            t.Span.End <= prefix.Length), $"Recovery escaped the damaged line in {text}");
        Require(!tree.Root.UsesTrailingComma, "An unfinished list cannot authorize a comma");
        if (prefix.EndsWith("n:,", StringComparison.Ordinal))
            Require(tree.Diagnostics.Any(d => d.Code == "MS1001" && d.Span == new TextSpan(prefix.Length - 2, 1)),
                "A bare colon must retain its lexical diagnostic");
        return tree;
    }

    private static void Controls()
    {
        // A newline alone is not a synchronization point. Include angle brackets
        // in both roles, contextual names, template text and an array constructor.
        foreach (string value in new[]
        {
            "Id<int>(n)", "Box<int>(n).item", "n < limit", "n == limit", "n[1..].Read(n)",
            "int[]()", "const is Box", "n\n is Box", "public.member", "x + +n", "':'",
            "$\"key:{Id<int>(n)}\"", "(int i)=>i<n"
        })
        {
            string source = Header + "int f(int n){return F(\r\n" + value + ",\n);}";
            var tree = SyntaxTree.ParseGiveText(new(source));
            Require(tree.ToFullString() == source && tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty &&
                tree.Root.UsesTrailingComma, $"Valid continuation rejected in {source}");
        }

        foreach (string call in new[] { "F(n,)", "F(n,,\n)", "F(n.,\n)", "F(n[0].,\n)", "F(n:,\n)" })
        {
            string source = "int f(int n){return " + call + ";}";
            var tree = SyntaxTree.ParseGiveText(new(source));
            Require(tree.ToFullString() == source && !tree.Diagnostics.IsEmpty, $"Accepted {source}");
        }
        var legacy = SyntaxTree.ParseText("int f(int n){return F(n,\n);}");
        Require(legacy.Diagnostics.Any(d => d.Code == "MS2005"), "Changed the legacy call grammar");
    }
}
