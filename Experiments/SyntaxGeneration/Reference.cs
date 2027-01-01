// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

// Test-only bridge for expressions. The supplied side uses the
// generated occurrence tree directly, with no input text or parser.
internal static partial class Reference
{
    private static Expression Project(Seen[] events, int index)
    {
        var children = Enumerable.Range(0, events.Length).Where(i => events[i].Parent == index).ToArray();
        Expression Child(int at) => Project(events, children[at]);
        string Text(int at) => events[children[at]].Token.Text;
        Call Invocation()
        {
            var arguments = children.Where(i => events[i].Slot == "arguments" && events[i].Kind != "Token")
                .Select(i => Project(events, i)).ToImmutableArray();
            return Child(0) switch
            {
                Name name => new Call(name.Text, arguments),
                Field member => new Call(member.Member, arguments, Receiver: member.Receiver),
                _ => throw new InvalidDataException("Expected a name or member callee.")
            };
        }
        return events[index].Kind switch
        {
            "Name" => new Name(Text(0)),
            "Member" => new Field(Child(0), Text(2)),
            "Call" => Invocation(),
            "Integer" => new GiveSyntax.Number(int.Parse(Text(0), CultureInfo.InvariantCulture)),
            "Group" => new Group(Child(1)),
            "Binary" => new Binary(Child(0), Text(1) switch
            {
                "+" => Plus, "-" => Minus, "*" => Star, _ => throw new InvalidDataException()
            }, Child(2)),
            _ => throw new InvalidDataException("Unsupported expression in the construction comparison.")
        };
    }

    private static SyntaxTree Construct(Expression body) =>
        new Document("Demo", [new Function("int", "main", [new("int", "n")], body,
            Visibility: Access.Public)]).ToSyntaxTree("Demo.gv");

    private static SyntaxTree Parse(string body) => SyntaxTree.ParseGiveText(new SourceText(
        "namespace Demo;\npublic int main(int n) { return " + body + "; }\n", "Demo.gv"));

    private static void CheckLocations(Observation[] cases)
    {
        const string header = "namespace Demo;\r\nimport Samples;\n\npublic int main(int x) {\n    return ";
        const string footer = ";\n}\r\n";
        static SyntaxTree Read(string body) =>
            SyntaxTree.ParseGiveText(new SourceText(header + body + footer, "Locations.gv"));

        // The checkout lexer attaches trivia to the following token. Compare
        // those gaps including trailing trivia owned by the pilot's last token.
        int[] examples = [0, 1, 2, 3, 4, 6, 7, 10, 11, 12, 13, 14, 17, 25, 26, 27, 28, 29, 31];
        foreach (int id in examples)
        {
            var sample = cases[id];
            var parsed = Read(sample.Text);
            if (!parsed.Diagnostics.IsEmpty || parsed.ToFullString() != header + sample.Text + footer)
                throw new Exception($"Parser round trip {id} failed. {string.Join(" ", parsed.Diagnostics)}");
            var tokens = parsed.Tokens.Where(t => t.Span.Start >= header.Length &&
                t.Span.Start <= header.Length + sample.Text.Length).ToArray();
            var leaves = sample.Events.Where(e => e.Kind == "Token").ToArray();
            if (tokens.Length != leaves.Length + 1 || tokens[^1].Kind != Semicolon)
                throw new Exception($"Unexpected token count for {id}.");
            string trailing = " ";
            for (int i = 0; i < leaves.Length; i++)
            {
                var expected = leaves[i];
                var token = tokens[i];
                if (token.Text != expected.Token.Text || token.Span.Start != header.Length + expected.Start ||
                    token.Span.End != header.Length + expected.End ||
                    string.Concat(token.LeadingTrivia.Select(t => t.Text)) != trailing + expected.Token.Leading)
                    throw new Exception($"Location or trivia mismatch for {id} at token {i}.");
                trailing = expected.Token.Trailing;
            }
            if (string.Concat(tokens[^1].LeadingTrivia.Select(t => t.Text)) != trailing)
                throw new Exception($"Lost trailing trivia in {id}.");
        }

        if (Read(cases[30].Text).Diagnostics.IsEmpty) throw new Exception("Single-line trailing comma accepted.");
        var damaged = Read(cases[5].Text);
        var missing = cases[5].Events[^1];
        var skipped = header.Length + missing.Start - missing.Token.Skipped.Length;
        if (damaged.ToFullString() != header + cases[5].Text + footer ||
            !damaged.Diagnostics.Any(d => d.Code == "MS1001" && d.Span.Start == skipped))
            throw new Exception("Skipped source or diagnostic location changed.");
        var repaired = damaged.WithChanges([new(new(header.Length + missing.FullStart,
            missing.FullEnd - missing.FullStart), ")")]);
        var fresh = Read(cases[6].Text);
        if (!repaired.Diagnostics.IsEmpty || repaired.ToFullString() != fresh.ToFullString() ||
            !repaired.Tokens.Select(t => (t.Text, t.Span)).SequenceEqual(fresh.Tokens.Select(t => (t.Text, t.Span))) ||
            damaged.ToFullString() != header + cases[5].Text + footer)
            throw new Exception("Repaired snapshot disagreed with a fresh parse.");
        Console.WriteLine($"PASS {examples.Length} parsed token and trivia comparisons, skipped-text location and repair.");
    }

    private static byte[] Execute(SyntaxTree tree, int? expected, Action<GiveCompilation, SyntaxTree>? inspect = null)
    {
        var compilation = new GiveCompilation([tree]);
        if (!compilation.Diagnostics.IsEmpty || compilation.Model is null ||
            !ReferenceEquals(compilation.Package!.SourceTree("Demo.gv"), tree))
            throw new Exception($"Did not compile the supplied tree. {string.Join(" ", compilation.Diagnostics)}");
        inspect?.Invoke(compilation, tree);
        var bytes = compilation.Model.Write();
        var reopened = EntryPackage.Read(bytes);
        var runner = new EntryRunner(reopened.Link(["Demo.main"], [])["Demo.main"],
            (_, _) => throw new Exception("Unexpected host."));
        foreach (bool prepared in new[] { false, true })
        {
            try
            {
                object result = prepared ? runner.Run([7]) : runner.RunChecked([7]);
                if (expected == null || !expected.Equals(result)) throw new Exception($"Unexpected result {result}.");
            }
            catch (OverflowException) when (expected == null) { }
        }
        return bytes;
    }

    public static void Check(Seed seed, Observation[] cases)
    {
        CheckLocations(cases);
        static Expression Num(int n) => new GiveSyntax.Number(n);

        void Match(Observation sample, Expression requested, int expected)
        {
            var direct = Construct(Project(sample.Events, 0));
            var control = Construct(requested);
            var parsed = Parse(sample.Text);
            if (!direct.IsConstructed || !control.IsConstructed || parsed.IsConstructed ||
                direct.ToFullString() != control.ToFullString() || !direct.ToFullString().Contains("return " + sample.Text + ";"))
                throw new Exception($"Unexpected grouping in {sample.Text}.");
            byte[] result = Execute(direct, expected);
            if (!result.SequenceEqual(Execute(control, expected)) || !result.SequenceEqual(Execute(parsed, expected)))
                throw new Exception($"Different models for {sample.Text}.");
        }

        void Case(int example, Expression requested, int expected)
        {
            Match(cases[example], requested, expected);
            Console.WriteLine($"PASS direct, constructed control and parsed {cases[example].Text} = {expected}.");
        }

        var sum = new Binary(new Binary(Num(2), Plus, Num(3)), Star, Num(4));
        Case(10, sum, 20);
        Case(11, new Binary(Num(int.MaxValue), Plus, new Binary(Num(1), Minus, Num(1))), int.MaxValue);
        Case(12, new Binary(Num(9), Minus, new Binary(Num(4), Minus, Num(1))), 6);
        Case(13, new Binary(Num(1), Plus, new Binary(Num(2), Plus, Num(3))), 6);
        Case(14, sum, 20);

        static int Apply(TokenKind op, int a, int b) => op switch
        {
            Plus => a + b, Minus => a - b, Star => a * b, _ => throw new InvalidOperationException()
        };
        TokenKind[] operators = [Plus, Minus, Star];
        foreach (var parent in operators)
        foreach (var child in operators)
        foreach (bool right in new[] { false, true })
        {
            var sample = Observation.Read(seed.Compare("Pilot.Operators", SyntaxFacts.GetText(parent)!,
                SyntaxFacts.GetText(child)!, right));
            if (right)
                Match(sample, new Binary(Num(10), parent, new Binary(Num(3), child, Num(2))),
                    Apply(parent, 10, Apply(child, 3, 2)));
            else
                Match(sample, new Binary(new Binary(Num(10), child, Num(3)), parent, Num(2)),
                    Apply(parent, Apply(child, 10, 3), 2));
        }
        Console.WriteLine("PASS all 18 parent, child and operand-side combinations.");

        Execute(Parse("2 + 3 * 4"), 14);
        Execute(Parse("9 - 4 - 1"), 4);
        Execute(Parse("2147483647 + 1 - 1"), null);
        Console.WriteLine("PASS lost-group controls (14, 4 and checked overflow).");
    }
}
