// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

// Exercise the public editor surface without binding, planning or running providers.
const string next = "\r\nint Next(){return 7;}";
const string arms = ") {var yes=WriteLine(n);return yes;} else {var no=ReadLine(k);return no;}}";
const string head = "int Ask(int n,int k){if ";
const string source = head + "(n < /* 🧭 */\r\n k" + arms + next;

static void Require(bool ok, string scenario)
{
    if (!ok) throw new InvalidOperationException(scenario);
}

static void CheckTape(SyntaxTree tree, string expected)
{
    Require(tree.ToFullString() == expected && tree.Tokens[^1].Kind == EndOfFile, "source round trip");
    int offset = 0;
    foreach (var token in tree.Tokens)
    {
        Require(token.FullSpan.Start == offset && !token.IsMissing, "token tape discontinuity");
        offset = token.Span.End;
    }
    Require(offset == expected.Length && tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 &&
        t.Span.Start <= expected.Length), "recovery token bounds");
    Require(tree.Diagnostics.All(d => d.Span.End <= expected.Length), "diagnostic bounds");
}

static ConditionalReturnSyntax Choice(SyntaxTree tree)
{
    Require(tree.Root.Functions is [{ Name.Text: "Ask" }, { Name.Text: "Next" }] &&
        tree.Root.Functions[1].Span.Start == tree.SourceText.Text.Length - next.Length + 2,
        "recovery changed the following function");
    var choice = tree.Root.Functions[0].ConditionalReturn ?? throw new InvalidOperationException("lost terminal if");
    Require(choice.Then.Reference?.Name.Text == "yes" && choice.Else.Reference?.Name.Text == "no",
        "recovery crossed a return arm");
    return choice;
}

static void Comparisons()
{
    var tree = SyntaxTree.ParseText(source);
    CheckTape(tree, source);
    var condition = Choice(tree).Condition;
    var right = condition.LimitReference!;
    int offset = source.IndexOf("k)", head.Length, StringComparison.Ordinal);
    Require(tree.Diagnostics.IsEmpty && condition.Limit == null &&
        condition.ChildNodes().SequenceEqual([condition.Left, right]) &&
        ReferenceEquals(tree.FindNode(offset), right) && tree.FindToken(offset) == right.Name,
        "dynamic operand navigation");
    Require(tree.FindNode(source.IndexOf("🧭", StringComparison.Ordinal)) == condition &&
        tree.FindToken(offset - 1) == right.Name, "comment or CRLF trivia ownership");

    var numeric = tree.WithChanges([new(right.Span, "-2147483648")]);
    var literal = Choice(numeric).Condition;
    Require(numeric.Diagnostics.IsEmpty && literal.LimitReference == null &&
        literal.Limit is { Minus.Kind: Minus, Number.Text: "2147483648" }, "reference to signed literal edit");

    foreach (string left in new[] { "n", "pair.value" })
    {
        var text = head + "(" + left + " < k" + arms + next;
        var original = SyntaxTree.ParseText(text);
        var damaged = original.WithChanges([new(new(head.Length, 1), "")]);
        CheckTape(damaged, text.Remove(head.Length, 1));
        var repaired = Choice(damaged).Condition;
        Require(damaged.MissingTokens is [{ Kind: OpenParen }] && damaged.Diagnostics.Length == 1 &&
            repaired.LimitReference?.Name.Text == "k" && repaired.Left.Port?.Text == (left == "n" ? null : "value"),
            "deleted '(' should preserve comparison operands");
        Require(original.Diagnostics.IsEmpty && original.ToFullString() == text, "edited previous snapshot");
    }

    var named = SyntaxTree.ParseText("int F(int n){if label(n){}else{}return n;}");
    Require(named.Diagnostics.IsEmpty && named.Root.Functions[0].Body is [IfSyntax { Name.Text: "label" }],
        "named if became terminal");
    foreach (string suffix in new[] { "", "-", "k.", "k < n", "\ud800", "🙂" })
    {
        string damaged = head + "(n < " + suffix + arms + next;
        var edit = SyntaxTree.ParseText(damaged);
        CheckTape(edit, damaged);
        Choice(edit);
        Require(!edit.Diagnostics.IsEmpty, "malformed comparison accepted");
    }
    var invalid = tree.WithChanges([new(right.Span, "🙂\ud800k")]);
    Require(invalid.Tokens.Where(t => t.Kind == Bad).Select(t => t.Span.Length).SequenceEqual([2, 1]) &&
        Choice(invalid).Condition.LimitReference?.Name.Text == "k", "UTF-16 error recovery");

    for (int end = head.Length; end < source.Length - next.Length; end++)
    {
        var edit = tree.WithChanges([new(TextSpan.FromBounds(end, source.Length), "")]);
        CheckTape(edit, source[..end]);
        Require(!edit.Diagnostics.IsEmpty && edit.FindNode(end) == edit.Root, $"incomplete prefix at {end}");
    }
}

static void Dialogue()
{
    string rules = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Conversation.msf"));
    foreach (string text in new[] { rules, rules.Replace(" = ", "=") })
    {
        var original = SyntaxTree.ParseText(text);
        Require(original.Diagnostics.IsEmpty && original.Root.Functions is [{ Name.Text: "Meet" }, { Name.Text: "Pause" }],
            "unexpected dialogue fixture");
        foreach (var token in original.Tokens.Where(t => t.Kind == Equal))
        {
            var changed = original.WithChanges([new(token.Span, "")]);
            CheckTape(changed, text.Remove(token.Span.Start, 1));
            Require(changed.Diagnostics.Length == 1 && changed.Root.Functions.Length == 2,
                $"deleted '=' split the dialogue at {token.Span.Start}");
            foreach (var (before, after) in original.Root.Functions.Zip(changed.Root.Functions))
            {
                Require(before.Name.Text == after.Name.Text && before.Body.Length == after.Body.Length &&
                    before.ScalarReturn?.Name.Text == after.ScalarReturn?.Name.Text, "lost dialogue steps");
                foreach (var (prior, current) in before.Body.Zip(after.Body))
                {
                    var invocation = (InvocationSyntax)((LetSyntax)prior).Expression;
                    Require(current is LetSyntax { Expression: InvocationSyntax call } &&
                        call.Arguments.Select(a => a.Name.Text).SequenceEqual(invocation.Arguments.Select(a => a.Name.Text)),
                        "lost invocation arguments");
                    if (token.Span.Start < prior.Span.Start || token.Span.Start >= prior.Span.End)
                        Require(current.Name.Text == prior.Name.Text, "neighboring binding changed");
                    else if (text[token.Span.Start - 1] != ' ')
                        Require(current.Name.IsMissing, "a merged name leaked into the local scope");
                }
            }
        }
    }

    // A real typed header after a broken body is still a declaration boundary.
    foreach (string header in new[] { "var Follow(int x){return x;}", "var Follow(){return 0;}", "var Follow(int){return 0;}" })
    {
        var tree = SyntaxTree.ParseText("int Broken(){\n" + header);
        Require(tree.Root.Functions is [_, { Name.Text: "Follow" }], "following header swallowed");
    }
}

static void Depth()
{
    foreach (int depth in new[] { 127, 128, 4096 })
    {
        string nested = string.Concat(Enumerable.Repeat("serial s{", depth)) + new string('}', depth);
        var text = head + "(n < k) {" + nested + "return yes;}else{return no;}}" + next;
        var tree = SyntaxTree.ParseText(text);
        CheckTape(tree, text);
        Choice(tree);
        Require(tree.Diagnostics.IsEmpty && tree.Root.DescendantNodes().OfType<RegionSyntax>().Count() == depth,
            $"lost nested statements at depth {depth}");
    }
}

Comparisons();
Dialogue();
Depth();
Console.WriteLine("PASS condition edits, dialogue recovery, UTF-16 navigation and depth");
