// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    private static void AuthoredTrivia()
    {
        var number = new GiveSyntax.Number(1) { LeadingTrivia = "\t/* increment 🐦 */" };
        var field = new Field(new Name("self") { LeadingTrivia = "\n/* owner */" }, "value")
            { LeadingTrivia = "\r" };
        var add = new Binary(field, Plus, number) { LeadingTrivia = " /* sum */" };
        var record = Foo with
        {
            LeadingTrivia = "// record\r\n",
            Fields = [Foo.Fields.Single() with { LeadingTrivia = "\t/* first */" }],
            Operations = [Foo.Operations.Single() with { LeadingTrivia = "// read\r    ", Result = add }]
        };
        var call = Getter with { Receiver = Instance with { LeadingTrivia = "/* make */" } };
        var main = MainFunction(Apply with { Arguments = [call] }) with
        {
            LeadingTrivia = "\r\n/* visible */",
            Parameters = [new("int", "n") { LeadingTrivia = "/* input */ " }]
        };
        var doc = new Document("Demo", [record, Identity, main])
        {
            LeadingTrivia = "// 𝄞\r\n\r/* start */\n",
            TrailingTrivia = "\r\n// end 🐦"
        };
        var tree = doc.ToSyntaxTree("Comments.gv");
        string source = tree.ToFullString();
        Check(source.StartsWith(doc.LeadingTrivia + "namespace Demo;", StringComparison.Ordinal) &&
            source.EndsWith(doc.TrailingTrivia, StringComparison.Ordinal) &&
            source.Contains("return  /* sum */\r\n/* owner */self.value + \t/* increment 🐦 */1;") &&
            source.Contains("Id(/* make */Foo(n).Get())"), "Missing authored trivia");
        Inspect.Verify(tree);
        var parsed = Printed(tree);
        SameSyntax(tree, parsed);
        Check(Execute(new([tree]), 8).SequenceEqual(Execute(new([parsed]), 8)), "Commented construction");

        var edited = tree.RewriteExpressions(site => site.Node is IntegerSyntax ? new GiveSyntax.Number(2) : null);
        Check(edited.IsConstructed && edited.ToFullString() == source.Replace("*/1;", "*/2;"), "Literal prefix changed");
        SameSyntax(edited, Printed(edited));
        Check(Execute(new([edited]), 9).SequenceEqual(Execute(new([Printed(edited)]), 9)), "Commented edit");
        var whole = tree.RewriteExpressions(site => site.Node is BinaryExpressionSyntax ? new GiveSyntax.Number(7) : null);
        Check(whole.ToFullString() == source.Replace("self.value + \t/* increment 🐦 */1", "7"),
            "Replacement lost outer or left child trivia");
        SameSyntax(whole, Printed(whole));
        Check(tree.ToFullString() == source && ReferenceEquals(doc, doc.RewriteExpressions(e => e)), "Original changed");

        foreach (var expression in new Expression[]
        {
            new Element(new Name("n") { LeadingTrivia = "/* receiver */" }, number, true),
            new Unary(Minus, number), new Binary(add, Star, number),
            new Group(number) { LeadingTrivia = "/* explicit */" },
            new Call("Use", [number, number], Receiver: field)
        })
        {
            var fragment = new Document("Demo", [MainFunction(expression)], ["Give.Console"])
                { LeadingTrivia = doc.LeadingTrivia }.ToSyntaxTree("Fragments.gv");
            SameSyntax(fragment, Printed(fragment));
        }

        foreach (var prefix in new string[] { "x", "/*", "// no newline", " /* valid */ + ", "\0", null! })
        {
            Reject<ArgumentException>(() => (doc with { LeadingTrivia = prefix }).ToSyntaxTree(), "Invalid header gap");
            Reject<ArgumentException>(() => tree.RewriteExpressions(site => site.Node is IntegerSyntax
                ? number with { LeadingTrivia = prefix } : null), "Invalid value gap");
        }
        Reject<ArgumentException>(() => (doc with { TrailingTrivia = "/* unfinished" }).ToSyntaxTree(), "Bad EOF");
        Reject<ArgumentException>(() => (doc with { TrailingTrivia = "namespace Other;" }).ToSyntaxTree(), "Added tokens");
        Check(tree.ToFullString() == source, "Rejected gap changed a published tree");
    }

    private static void ContextualEdits()
    {
        const string division = "namespace Demo;\npublic int main(int n){return n/1;}";
        var divisor = Read(division);
        var two = new GiveSyntax.Number(2) { LeadingTrivia = "/* divisor */" };
        var changed = divisor.ReplaceExpression(divisor.FindOccurrence(division.IndexOf('1')), two);
        SameSyntax(changed, Read(division.Replace("/1", "/ /* divisor */2")));
        Execute(new([changed]), 3);

        const string choice = "namespace Demo;\nint F(int n){return n switch { A(x) => x, B() => 0 };}";
        var before = Read(choice);
        Check(before.Diagnostics.IsEmpty, "Switch fixture");
        var sum = new Binary(new Name("n"), Plus, new GiveSyntax.Number(1));
        var after = before.ReplaceExpression(before.FindOccurrence(choice.IndexOf("n switch", StringComparison.Ordinal)), sum);
        SameSyntax(after, Read(choice.Replace("n switch", "(n + 1) switch")));
        Check(after.Root.Functions.Single().ReturnExpression is SwitchExpressionSyntax
            { Subject: ParenthesizedExpressionSyntax { Expression: BinaryExpressionSyntax } }, "Switch subject grouping");

        var bit = new Group(new Name("bit"));
        foreach (var op in new[] { Plus, Minus })
        foreach (var left in new Expression[] { bit, new Unary(Plus, bit), new Binary(new Name("n"), Star, bit) })
        {
            var result = new Binary(left, op, new GiveSyntax.Number(1));
            var direct = new Document("Demo", [MainFunction(result)]).ToSyntaxTree();
            SameSyntax(direct, Printed(direct));
            Check(direct.Root.Functions.Single().ReturnExpression is BinaryExpressionSyntax, "Group became a cast");
        }
        const string ambiguous = "namespace Demo; public int main(int n){return (n)/* gap */+1;}";
        var grouped = Read(ambiguous);
        int position = ambiguous.LastIndexOf("(n)", StringComparison.Ordinal);
        var inner = grouped.ReplaceExpression(grouped.FindOccurrence(position + 1), new Name("bit"));
        var outer = grouped.ReplaceExpression(grouped.FindOccurrence(position), bit);
        SameSyntax(inner, Read(ambiguous.Replace("(n)", "((bit))")));
        SameSyntax(outer, inner);
        Reject<ArgumentException>(() => new Edit(t => t.Span.Start == position + 1 ? "bit" : null).Rewrite(grouped),
            "Lexical rewrite silently converted a group to a cast");
        Execute(new([grouped]), 8);

        const string cast = "namespace Demo; public int main(int bit){return (bit)/* gap */1;}";
        var original = Read(cast);
        var operand = original.FindOccurrence(cast.IndexOf('1'));
        foreach (var (value, expected) in new (Expression, string)[]
        {
            (new GiveSyntax.Number(-1), "(-1)"),
            (new Unary(Plus, new Name("bit")) { LeadingTrivia = "/* sign */" }, "(/* sign */+bit)"),
            (new Unary(Minus, new Name("bit")), "(-bit)"),
            (new Group(new GiveSyntax.Number(-1)), "(-1)"),
            (new GiveSyntax.Number(2), "2")
        })
        {
            var edited = original.ReplaceExpression(operand, value);
            Check(edited.Root.Functions.Single().ReturnExpression is UnaryExpressionSyntax
                { Operator.Text: "bit" }, "Cast became arithmetic after replacing its operand");
            SameSyntax(edited, Read(cast.Replace("1;", expected + ";")));
        }
        Check(original.ToFullString() == cast, "Cast edit changed the original snapshot");

        const string selection = """
            namespace Values;
            public union Either { Left(int value); Right(int value); }
            public int Read(int n){
                var a=Either.Left(n);
                var bit=Either.Right(n);
                return (a)/* gap */ switch {Left(x)=>0,Right(y)=>y};
            }
            """;
        const string test = """
            namespace Values;
            private shape Nonzero { int value; requires Check; }
            private record Item { int value; }
            private bool Check(int value){return value!=0;}
            public int Read(int n){
                var a=Item(0);
                var bit=Item(n);
                return if((a)/* gap */ is Nonzero){n}else{0};
            }
            """;
        var client = Read("namespace Demo; import Values; public int main(int n){return Read(n);}", "Client.gv");
        foreach (var source in new[] { selection, test })
        {
            var tree = Read(source);
            var initial = new GiveCompilation([client, tree], entries: ["Demo.main"]);
            Execute(initial, 0);
            int start = source.IndexOf("(a)", StringComparison.Ordinal);
            var subject = tree.FindOccurrence(start);
            var whole = tree.ReplaceExpression(subject, bit);
            var name = tree.ReplaceExpression(tree.FindOccurrence(start + 1), bit.Value);
            var expected = Read(source.Replace("(a)", "((bit))"));
            SameSyntax(whole, expected);
            SameSyntax(name, whole);
            var edited = new GiveCompilation([client, whole], entries: ["Demo.main"], previous: initial);
            Check(Execute(edited, 7).SequenceEqual(Execute(new([client, expected], entries: ["Demo.main"]), 7)),
                "Edited subject differs from fresh grouping");
            var missing = tree.ReplaceExpression(subject, new Group(new Name("missing")));
            var refused = new GiveCompilation([client, missing], entries: ["Demo.main"], previous: edited);
            Check(missing.Diagnostics.IsEmpty && refused.Model == null && !refused.Diagnostics.IsEmpty,
                "Unknown subject survived grouping");
            Reject<ArgumentException>(() => whole.ReplaceExpression(subject, bit), "Accepted a stale subject");
            Check(tree.ToFullString() == source, "Subject edit changed the original snapshot");
        }
    }
}
