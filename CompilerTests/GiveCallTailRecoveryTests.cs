// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GiveCallTailRecoveryTests
{
    private const string Start = "T H<T>(T x){return x;} int Bad(int[] xs){var n=0;foreach(var x in xs){n++;n++;var a=";
    private const string End = "}return n;} int Kept(int x){return x;}";

    public static void Test()
    {
        foreach (string fragment in new[] { "H<int>(", "H<int>(x,", "H<int>(x.", "H<int>(x[0", "F(H<int>(x,", "H<int>(x +" })
        foreach (string gap in new[] { " // next 🌻\r\n", " /* line\nbreak */ " })
        foreach (string sibling in new[] { "n++;", "n--;", "n+=x;", "n>>=1;", "break;", "continue;" })
        {
            string prefix = Start + fragment;
            string source = prefix + gap + sibling + End;
            var tree = SyntaxTree.ParseGiveText(new(source));
            var point = new TextSpan(prefix.Length, 0);
            var statements = tree.Root.DescendantNodes().OfType<RepeatSyntax>().Single().Body.Statements;
            if (tree.ToFullString() != source || tree.Diagnostics is not [var issue] || issue.Span != point ||
                tree.MissingTokens.IsEmpty || tree.MissingTokens.Any(t => !t.IsMissing || t.Span != point) ||
                statements is not [_, _, LetSyntax binding, AssignmentSyntax or TransferSyntax] ||
                binding.Span.End != prefix.Length ||
                !binding.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.Name.Text == "H" && c.TypeArgument != null) ||
                statements[^1].Span != new TextSpan(prefix.Length + gap.Length, sibling.Length) ||
                tree.Root.Functions[^1].Name.Text != "Kept")
                throw new InvalidOperationException(source);
        }

        // Contextual names and adjacent signs can still begin complete arguments.
        foreach (string argument in new[] { "break", "continue,", "n++x", "n--x", "n + +x", "n < x, x > (n)" })
        {
            string source = Start + "H<int>(\n" + argument + ");" + End;
            var tree = SyntaxTree.ParseGiveText(new(source));
            if (tree.ToFullString() != source || !tree.Diagnostics.IsEmpty || !tree.MissingTokens.IsEmpty)
                throw new InvalidOperationException(source);
        }
    }
}
