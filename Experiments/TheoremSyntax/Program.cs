// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

// Syntax only. No rule names, premise references or types are resolved here.
static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static SyntaxTree Parse(string code, bool valid = true)
{
    var tree = SyntaxTree.ParseGiveText(new SourceText(code));
    Check(tree.ToFullString() == code, "Lost token or trivia.");
    Check(tree.Diagnostics.IsEmpty == valid, $"{code}\n{string.Join("\n", tree.Diagnostics)}");
    Check(!valid || tree.MissingTokens.IsEmpty, "Unexpected insertion.");
    return tree;
}

const string ordinal = """
    theorem OrdinalRead(int[] c, int i) proves c[i] == i {
        requires ForAll(c, j, c[j] == j);
        requires InBounds(c, i);
        by Instantiate(0, i, 1);
        rewrite forward;
    }
    """;
const string twice = """
    theorem DoubleRate(int[] rates, int x) proves rates[x] == x+x {
        requires ForAll(rates, row, rates[row] == row+row);
        requires InBounds(rates, x);
        by Instantiate(0, x, 1);
        rewrite forward;
    }
    """;
const string keep = "theorem KeepLeft(int x) proves x+0 == x { by AddZero(x); rewrite forward; }";
var code = "namespace Give.Collections;\r\n/* 🪴 */ private " + ordinal + "\r\nprivate " + twice;
var tree = Parse(code);
var root = tree.Root;
Check(root.Types.IsEmpty && root.Functions.IsEmpty && root.Theorems.Length == 2 && root.UsesArrays, "Root shape.");
var first = root.Theorems[0];
string Slice(TextSpan span) => code[span.Start..span.End];
Check(first is { Keyword.Text: "theorem", Name.Text: "OrdinalRead",
    ParameterTypes: [{ Text: "int[]" }, { Text: "int" }], Parameters: [{ Text: "c" }, { Text: "i" }],
    Conclusion: BinaryExpressionSyntax { Left: IndexExpressionSyntax, Operator.Kind: TokenKind.EqualEqual },
    Premises: [InvocationSyntax { Name.Text: "ForAll", Arguments.Length: 3 },
        InvocationSyntax { Name.Text: "InBounds", Arguments.Length: 2 }],
    Steps: [InvocationSyntax { Name.Text: "Instantiate", Arguments.Length: 3 }],
    Rewrite: { Kind: TokenKind.Identifier, Text: "forward" } }, "OrdinalRead shape.");
Check(Slice(first.Span) == ordinal && Slice(first.Conclusion.Span) == "c[i] == i" &&
    Slice(first.Premises[0].Span) == "ForAll(c, j, c[j] == j)" &&
    Slice(first.Steps[0].Span) == "Instantiate(0, i, 1)" && Slice(first.Rewrite!.Span) == "forward", "Clause spans.");
Check(root.Theorems[1].Conclusion is BinaryExpressionSyntax { Right: BinaryExpressionSyntax { Operator.Text: "+" } } &&
    root.DescendantNodes().OfType<IndexExpressionSyntax>().Count() == 4, "Nested arguments and precedence.");
Check(first.ChildNodes().SequenceEqual([first.Conclusion, .. first.Premises, .. first.Steps]) &&
    ReferenceEquals(tree.FindNode(code.IndexOf("[j]", StringComparison.Ordinal)),
        first.Premises[0].DescendantNodes().OfType<IndexExpressionSyntax>().Single()) &&
    ReferenceEquals(tree.FindNode(first.Rewrite!.Span.Start), first), "Child order and cursor navigation.");

var edited = tree.WithChanges([new(first.Span, keep)]);
Check(edited.Diagnostics.IsEmpty && edited.Root.Theorems[0] is { Name.Text: "KeepLeft", Premises.IsEmpty: true,
    Steps: [InvocationSyntax { Name.Text: "AddZero" }] } && tree.ToFullString() == code, "Edit invalidated original.");
var mixed = Parse("""
    record theorem { int value; }
    theorem proves(int by) { return theorem(by); }
    theorem requires(int[] unused, int rewrite) proves rewrite == rewrite {
        requires rewrite >= 0;
        by Other(rewrite);
        by More(0);
    }
    int theorem(int requires, int forward) { return proves(requires).value + forward; }
    """).Root;
Check(mixed.ChildNodes().ToArray() is [TypeDeclarationSyntax, FunctionSyntax { ReturnType.Text: "theorem" },
    TheoremSyntax { Steps.Length: 2, Rewrite: null }, FunctionSyntax { Name.Text: "theorem" }] &&
    mixed.UsesArrays, "Contextual names, source order, optional rewrite and unused array parameter.");
Check(Parse("theorem proves(int bit) proves (bit)+0 == bit { by Rule(bit); }").Root.Theorems.Single().Conclusion
    is BinaryExpressionSyntax { Left: BinaryExpressionSyntax { Left: ParenthesizedExpressionSyntax } },
    "A value parameter shadowing a cast spelling must group.");
Check(Parse("record Box<T> { T it; } theorem Same(Box<Box<int>> x) proves x == x { by Reflexive(x); }")
    .Root.Theorems.Single().ParameterTypes.Single().Text == "Box<Box<int>>", "Nested parameter type.");
Check(!SyntaxTree.ParseText(keep).Diagnostics.IsEmpty, "Proof syntax escaped the Give parser.");

foreach (string clauses in new[]
{
    "by Rule(x); requires P(x);", "by Rule(x); rewrite reverse;",
    "by Rule(x); rewrite forward; by Rule(x);", "by Rule(x); rewrite forward; rewrite forward;",
    "by Rule(x)", "requires P(x) by Rule(x);", "by Rule(x); rewrite forward"
})
{
    var broken = Parse("theorem Bad(int x) proves x==x { " + clauses + " }\n" + keep, false);
    Check(broken.Diagnostics.Any(d => d.Code == "GV2110") && broken.Root.Theorems.Last().Name.Text == "KeepLeft",
        $"Expected a clause diagnostic and recovery at the following declaration for '{clauses}'.");
}
Parse("theorem Bad(int x) proves x==x { by ; }", false);
const int depth = 4096;
var grouped = "theorem Deep(int x) proves x==x { by Rule(" + new string('(', depth) + "x" + new string(')', depth);
Check(Parse(grouped + "); }").Root.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Count() == depth,
    "Lost a grouped theorem argument.");
Parse(grouped + "; }", false);
foreach (int end in Enumerable.Range(0, ordinal.Length))
{
    var partial = Parse(ordinal[..end], false);
    Check(partial.Root.DescendantNodes().All(n => n.Span.End <= end), "Recovery node past EOF.");
}
// Removing a token can leave another valid expression. Check the recovery
// invariants independently of whether each individual edit is an error.
var snapshot = Parse(ordinal);
foreach (var token in snapshot.Tokens.Where(t => t.Kind != TokenKind.EndOfFile))
{
    var changed = snapshot.WithChanges([new(token.Span, "")]);
    string expected = ordinal.Remove(token.Span.Start, token.Span.Length);
    Check(changed.ToFullString() == expected && changed.Root.DescendantNodes().All(n => n.Span.End <= expected.Length),
        "Token deletion corrupted the snapshot.");
}
CallbackSyntax.Test();
Console.WriteLine("PASS theorem syntax, navigation, contextual names, edits, invalid clauses and prefix recovery.");
