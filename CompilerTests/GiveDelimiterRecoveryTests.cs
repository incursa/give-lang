// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GiveDelimiterRecoveryTests
{
    private const string Header =
        "record Box<T>{T item;} T Id<T>(T x){return x;} T First<T,U>(T a,U b){return a;} " +
        "int Bad(int[] n){var v=";

    public static void Test()
    {
        foreach (string fragment in new[]
        {
            "Id<Box<int>", "Id<int", "Id<Box<Box<int>>", "First<int,int", "F(First<Box<int>,int"
        })
            Check(fragment, TokenKind.Greater);

        foreach (string fragment in new[]
        {
            "n[0", "Id<int>(n[0", "F(Id<int>(n[1..^1", "F(n[Id<int>(n[0])", "n.Read(n[i"
        })
            Check(fragment, TokenKind.CloseBracket);

        // A real close, read, comparison or type test can cross a line break.
        foreach (string expression in new[]
        {
            "Id<Box<int>\n>(x)", "Id<Box<Box<int>>\n>(x)", "First<int,int\n>(1,2)",
            "Id<int>(n[i\r\n])", "F(\n n[n[0]] == x,\n)", "F(Id < x,y\n is Box)", "n[x\n is Box]"
        })
        {
            string source = Header + expression + ";return v;}";
            var tree = SyntaxTree.ParseGiveText(new(source));
            Require(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty && tree.ToFullString() == source, source);
        }
    }

    private static void Check(string fragment, TokenKind expected)
    {
        string prefix = Header + fragment;
        foreach (string gap in new[] { " // unfinished 🌻\r\n", "/* next\r */" })
        foreach (string next in new[]
        {
            "T Kept<T>(T x){return x;}", "int[] Kept(int[] x){return x;}", "record Kept<T>{T value;}",
            "Box<int> kept=Box<int>(7);", "int[] kept=int[]();", "is kept=7;", "n[n[0]+1]=7;"
        })
        {
            string source = prefix + gap + next + (next.EndsWith(';') ? "return v;}" : "");
            var tree = SyntaxTree.ParseGiveText(new(source));
            var insertion = new TextSpan(prefix.Length, 0);
            Require(tree.ToFullString() == source && !tree.Root.UsesTrailingComma, source);
            Require(tree.Diagnostics is [{ Code: "MS2001" } error] && error.Span == insertion, source);
            Require(tree.MissingTokens is [var first, ..] && first.Kind == expected &&
                tree.MissingTokens.All(t => t.IsMissing && t.Span == insertion), source);
            var span = new TextSpan(prefix.Length + gap.Length, next.Length);
            Require(tree.Root.DescendantNodes().Any(node => node.Span == span &&
                node is FunctionSyntax or TypeDeclarationSyntax or StatementSyntax), source);
        }
    }

    private static void Require(bool condition, string source)
    {
        if (!condition) throw new InvalidOperationException($"Unexpected delimiter recovery in {source}");
    }
}
