// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;

internal static partial class Reference
{
    // This test adapter covers the frontend example's simple signatures and
    // single-return bodies. Read slots directly. No spelling is reparsed here.
    private static SyntaxTree ProjectDemo(Seen[] events)
    {
        int[] Children(int index, string slot) => [.. Enumerable.Range(0, events.Length)
            .Where(i => events[i].Parent == index && events[i].Slot == slot)];
        int One(int index, string slot) => Children(index, slot).Single();
        string Token(int index, string slot) => events[One(index, slot)].Token.Text;
        string Type(int index) => events[index].Kind == "TypeName" ? Token(index, "identifier")
            : throw new InvalidDataException("Expected a simple type.");
        Parameter Port(int index) => new(Type(One(index, "type")), Token(index, "name"));
        Access Modifier(int index) => Children(index, "visibility") switch
        {
            [] => Access.Implicit,
            [int access] => Token(access, "keyword") switch
            {
                "private" => Access.Private, "internal" => Access.Internal, "public" => Access.Public,
                _ => throw new InvalidDataException("Unexpected modifier.")
            },
            _ => throw new InvalidDataException("Unexpected modifier count.")
        };
        Function Signature(int index)
        {
            int statement = One(One(index, "body"), "statements");
            if (events[statement].Kind != "Return") throw new InvalidDataException("Expected a return.");
            string? variable = Children(index, "typeParameters") switch
            {
                [] => null,
                [int parameters] => Token(One(parameters, "names"), "identifier"),
                _ => throw new InvalidDataException("Unexpected type parameter list.")
            };
            return new(Type(One(index, "result")), Token(index, "name"),
                [.. Children(index, "parameters").Where(i => events[i].Kind == "Parameter").Select(Port)],
                Project(events, One(statement, "value")), variable, Modifier(index));
        }
        Declaration DeclarationAt(int index)
        {
            if (events[index].Kind == "Function") return Signature(index);
            if (events[index].Kind != "Record") throw new InvalidDataException("Expected a record or function.");
            var members = Children(index, "members");
            return new Record(Token(index, "name"),
                [.. members.Where(i => events[i].Kind == "Field").Select(Port)],
                [.. members.Where(i => events[i].Kind == "Operation").Select(Signature)], Modifier(index));
        }

        string name = Token(One(One(0, "header"), "parts"), "identifier");
        return new Document(name, [.. Children(0, "declarations").Select(DeclarationAt)]).ToSyntaxTree("Demo.gv");
    }

    // The checkout lexer assigns each gap to the next token, including EOF.
    // Check every editor offset, including positions inside surrogate pairs.
    public static SyntaxTree ParseDocument(Observation sample, string path)
    {
        var parsed = SyntaxTree.ParseGiveText(new SourceText(sample.Text, path));
        if (!parsed.Diagnostics.IsEmpty || parsed.ToFullString() != sample.Text)
            throw new Exception($"Parsing {path} failed. {string.Join(" ", parsed.Diagnostics)}\n{sample.Text}");
        var leaves = sample.Events.Where(item => item.Kind == "Token").ToArray();
        if (leaves.Length != parsed.Tokens.Length || parsed.Tokens[^1].Kind != TokenKind.EndOfFile)
            throw new Exception($"Token count or EOF mismatch in {path}.");
        int position = 0;
        string gap = "";
        for (int i = 0; i < leaves.Length; i++)
        {
            var expected = leaves[i];
            var actual = parsed.Tokens[i];
            if (actual.Text != expected.Token.Text || actual.Span != TextSpan.FromBounds(expected.Start, expected.End) ||
                actual.FullSpan.Start != position ||
                string.Concat(actual.LeadingTrivia.Select(t => t.Text)) != gap + expected.Token.Leading)
                throw new Exception($"Token or trivia mismatch in {path} at {i}.");
            while (position < actual.Span.End)
            {
                if (!ReferenceEquals(parsed.FindToken(position), actual))
                    throw new Exception($"Unexpected token at offset {position} in {path}.");
                position++;
            }
            gap = expected.Token.Trailing;
        }
        if (position != sample.Text.Length || gap.Length != 0 ||
            !ReferenceEquals(parsed.FindToken(position), parsed.Tokens[^1]))
            throw new Exception($"Lost final trivia in {path}.");
        return parsed;
    }

    private static void CheckCalls(GiveCompilation compilation, SyntaxTree tree)
    {
        var model = compilation.GetSemanticModel(tree);
        var calls = tree.Root.DescendantNodes().OfType<InvocationSyntax>().ToArray();
        var id = model.GetCall(calls.Single(c => c.Name.Text == "Id"));
        if (id?.Binding is not { Inferred: true, ResultType: "int", TypeArgument: "int" })
            throw new Exception("Expected Id<int> from the compilation.");
        var getter = calls.SingleOrDefault(c => c.Name.Text == "Get");
        if (getter == null) return;
        var use = model.GetCall(getter);
        if (use?.Binding is not { DeclaringType: "Foo", ResultType: "int" } ||
            !ReferenceEquals(use.Symbol?.Declaration, tree.Root.Types.Single().Members.Single()) ||
            id.Syntax.Arguments.Single().Span != getter.Span ||
            tree.SourceText.Text[getter.Span.Start..getter.Span.End] != "Foo(n).Get()")
            throw new Exception("Lost the member declaration or argument occurrence.");
    }

    public static void CheckDemo(Observation[] cases)
    {
        int[] values = [8, 9, 7, 8];
        for (int i = 0; i < cases.Length; i++)
        {
            var direct = ProjectDemo(cases[i].Events);
            var parsed = ParseDocument(cases[i], "Demo.gv");
            if (!direct.IsConstructed || parsed.IsConstructed ||
                !direct.Tokens.Select(t => (t.Kind, t.Text)).SequenceEqual(parsed.Tokens.Select(t => (t.Kind, t.Text))))
                throw new Exception("Constructed and parsed document tokens differ.");
            if (i == 4)
            {
                foreach (var tree in new[] { direct, parsed })
                {
                    var compilation = new GiveCompilation([tree]);
                    var error = compilation.Diagnostics.Single();
                    var token = tree.Tokens.Single(t => t.Text == "Missing");
                    if (compilation.Model != null || compilation.Package != null || error.Document != tree.SourceText ||
                        error.Diagnostic.Code != "GV2011" || error.Diagnostic.Span != token.Span)
                        throw new Exception($"Unexpected member failure. {error}");
                }
                continue;
            }
            var bytes = Execute(direct, values[i], CheckCalls);
            if (!bytes.SequenceEqual(Execute(parsed, values[i], CheckCalls)))
                throw new Exception($"Different document models in case {i}.");
        }
        Console.WriteLine("PASS constructed and parsed documents, inferred Id<int>, results 8/9/7/8 and missing member GV2011.");
    }
}
