// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Give v3 syntax and binding checks independent of the execution backend.</summary>
internal static class BitwiseTests
{
    private static readonly string[] Bits = ["&", "^", "|", "<<", ">>", ">>>"];

    public static void Test()
    {
        Precedence();
        Types();
        Compatibility();
        Console.WriteLine("PASS bitwise precedence, widths, count types, source spans and compatibility");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Bitwise: " + reason);
    }

    private static void Precedence()
    {
        string[][] levels = [["|"], ["^"], ["&"], ["<<", ">>", ">>>"], ["+", "-"], ["*", "/", "%"]];
        for (int i = 0; i < levels.Length; i++)
        for (int j = 0; j < levels.Length; j++)
        foreach (string first in levels[i])
        foreach (string second in levels[j])
        {
            string source = $"int main(){{return 7{first}2{second}1;}}";
            var tree = SyntaxTree.ParseText(source);
            Require(tree.Diagnostics.IsEmpty && tree.ToFullString() == source, source);
            var root = (BinaryExpressionSyntax)tree.Root.Functions.Single().ReturnExpression!;
            // Equal precedence associates to the left, including mixed shifts.
            bool left = i >= j;
            Require(root.Operator.Text == (left ? second : first) &&
                (left ? root.Left : root.Right) is BinaryExpressionSyntax nested &&
                nested.Operator.Text == (left ? first : second), source);
            for (int offset = root.Operator.Span.Start; offset < root.Operator.Span.End; offset++)
                Require(tree.FindToken(offset) == root.Operator && tree.FindNode(offset) == root, source);
        }

        foreach (string expr in new[] { "1 < < 1", "1 > > 2", "1 >> > 2", "1 >>>> 2", "1 &", "1 ||", "2 &&" })
        {
            var tree = SyntaxTree.ParseText($"int main(){{return {expr};}}int Next(){{return 0;}}");
            Require(!tree.Diagnostics.IsEmpty && tree.Root.Functions[^1].Name.Text == "Next", expr);
        }
        foreach (int depth in new[] { 64, 65, 4096 })
        {
            string source = "int main(){return 1" + string.Concat(Enumerable.Repeat(">>>1", depth)) + ";}";
            var tree = SyntaxTree.ParseText(source);
            Require(tree.Diagnostics.IsEmpty && tree.Root.DescendantNodes().OfType<BinaryExpressionSyntax>()
                .Count(b => b.Operator.Kind == TokenKind.UnsignedShiftRight) == depth, "shift chain");
        }
    }

    private static void Types()
    {
        static void Check(string source, string? error = null)
        {
            var tree = SyntaxTree.ParseText(source);
            Require(tree.Diagnostics.IsEmpty, source);
            var errors = DataCompiler.BindGive(tree).Diagnostics;
            Require(error == null ? errors.IsEmpty : errors is [var e] && e.Code == error,
                source + " " + string.Join(", ", errors));
        }

        foreach (string op in Bits)
        {
            Check($"long main(long n){{return n{op}1;}}");
            Check($"int main(int n){{return n{op}1;}}");
            Check($"int main(long n){{return n{op}1;}}", "MS5109");
            Check($"int main(text n){{return n{op}1;}}", "MS5108");
            Check($"int main(text n){{return 1{op}n;}}", "MS5108");
            if (op.Length == 1)
            {
                Check($"long main(long n){{return 1{op}n;}}");
                Check($"int main(long n){{return 1{op}n;}}", "MS5109");
            }
            else
            {
                Check($"long main(long n){{return n{op}n;}}", "MS5108");
                Check($"int main(){{return 1;}}int Dormant(){{return 1{op}2147483648;}}", "MS5108");
                // Range failures depend on demand. They are not type errors.
                Check($"int main(int n){{return if(n){{1{op}-1}}else{{1{op}32}};}}");
                Check($"long main(long n){{return n{op}Narrow(n);}}");
            }
        }
        Check("long main(long n){return if(n&3<1<<2){n>>>1}else{n^-1};}");
        Check("record Word { long bits; } long main(int n){return Word(Widen(n)<<32).bits | n;}");
    }

    private static void Compatibility()
    {
        foreach (string op in Bits)
        {
            string source = $"int main(){{return 1{op}2;}}";
            var tree = SyntaxTree.ParseText(source);
            var span = new TextSpan(source.IndexOf(op, StringComparison.Ordinal), op.Length);
            Require(new Compilation(tree).Emit().Diagnostics is [{ Code: "MS3060" } flow] &&
                flow.Span == span && DataCompiler.AnalyzeLibrary(tree, ["main"]).Diagnostics is
                [{ Code: "MS5100" } library] && library.Span == span, source);
            string helper = $"int Mask(int n){{return n{op}1;}}";
            foreach (var (profile, program) in new[]
            {
                ("data", "text main(text s){return s;}"),
                ("text", "text main(text s){return s;}"),
                ("records", "long main(lines s){return Sum(Map(Decode(s,Numbers.Int32),Mask));}"),
                ("segments", "indexed main(bytes b){return Indexed(Map(Lengths(Segments(b,2)),Mask));}")
            })
            {
                var project = new GiveProject(profile, SyntaxTree.ParseText(program + helper)) { CheckedCollections = true };
                Require(!project.Analyze().Diagnostics.IsEmpty, profile + " accepted " + op);
            }
        }
    }
}
