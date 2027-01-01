// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static partial class Oracle
{
    private static Part UnitEntry(string line)
    {
        Part Import(string suffix) => Node("imports", "Import", T("keyword", "import", line),
            Node("parts", "Part", T("identifier", "Frontend", " ")), T("parts", "."),
            Node("parts", "Part", T("identifier", suffix)), T("semicolon", ";"));
        Part Entry(string name, Part value) => Node("declarations", "Function",
            Visibility("public", line + line), TypePart("result", "string", " "), T("name", name, " "),
            T("open", "("), Parameter("string", "source"), T("close", ")"),
            ReturnBlock(value, line + "    ", line));
        var source = Name("arguments", "source");
        return Node("root", "Unit", Header("Frontend"), Import("Assemble"), Import("Parser"),
            Entry("Lex", Call("value", "Inspect", source, " ")),
            Entry("main", Call("value", "Parse", Call("arguments", "Tokens", source), " ")), T("eof", "", line));
    }

    private static Part BrowserUnit(string line) =>
        Node("root", "Unit", Header("Browser"),
            Node("imports", "Import", T("keyword", "import", line),
                Node("parts", "Part", T("identifier", "Playground", " ")), T("semicolon", ";")),
            Node("declarations", "Function", Visibility("public", line + line), TypePart("result", "bytes", " "),
                T("name", "main", " "), T("open", "("), Parameter("string", "source"), T("close", ")"),
                ReturnBlock(Call("value", "Compile", Name("arguments", "source"), " "))), T("eof", "", line));

    private static Part LexerUnit(string line)
    {
        Part Field(string type, string name)
        {
            var field = type == "Trivia[]"
                ? Node("type", "ArrayType", TypePart("element", "Trivia", line + "    "), T("open", "["), T("close", "]"))
                : TypePart("type", type, line + "    ");
            return Node("members", "Field", field, T("name", name, " "), T("semicolon", ";"));
        }
        var header = Node("header", "Namespace", T("keyword", "namespace"),
            Node("parts", "Part", T("identifier", "Frontend", " ")), T("parts", "."),
            Node("parts", "Part", T("identifier", "Lexer")), T("semicolon", ";"));
        var token = Node("declarations", "Record", Visibility("public", line + line), T("keyword", "record", " "),
            T("name", "Token", " "), T("open", "{", " "), Field("Kind", "kind"), Field("string", "text"),
            Field("int", "start"), Field("int", "width"), Field("Trivia[]", "leading"), Field("Fragment", "fragment"),
            T("close", "}", line));
        return Node("root", "Unit", header, token, T("eof", "", line));
    }

    private static Part TokenRecord(string line, int example)
    {
        Part Field(string type, string name) => Node("members", "Field", TypePart("type", type, line + "    "),
            T("name", name, " "), name == "start" && example is 2 or 5
                ? new Part("semicolon", "Token", new("", Skipped: "@", Missing: true, Diagnostic: "missing semicolon"))
                : T("semicolon", ";"));
        return Node("declarations", "Record", Visibility("public", line + line), T("keyword", "record", " "),
            T("name", "Token", " "), T("open", "{", " "), Field("string", "kind"), Field("string", "text"),
            Field("int", "leadingStart"), Field("int", "start"), Field("int", example == 5 ? "extent" : "width"),
            T("close", "}", line));
    }

    private static Part TokenUnit(string line, int example)
    {
        var header = Node("header", "Namespace", T("keyword", "namespace"),
            Node("parts", "Part", T("identifier", "Frontend", " ")), T("parts", "."),
            Node("parts", "Part", T("identifier", "Assemble")), T("semicolon", ";"));
        var local = Node("statements", "Local", TypePart("type", "var", "\n    "), T("name", "token", " "),
            T("equals", "=", " ", " "), Node("value", "Index", Name("receiver", "tokens"),
                T("open", "["), Name("index", "i"), T("close", "]")), T("semicolon", ";"));
        var value = Node("value", "Binary",
            Node("left", "Member", Name("receiver", "token"), T("dot", "."), T("name", "start")), Op("+"),
            Node("right", "Member", Name("receiver", "token"), T("dot", "."), example == 4
                ? new Part("name", "Token", new("", Missing: true, Diagnostic: "missing member"))
                : T("name", "width")));
        var body = Node("body", "Block", T("open", "{", " "), local,
            Node("statements", "Return", T("keyword", "return", "\r\n    ", " "), value, T("semicolon", ";")),
            T("close", "}", "\n"));
        var function = Node("declarations", "Function", Visibility("private", "\n\n"),
            TypePart("result", "int", " "), T("name", "End", " "), T("open", "("),
            Node("parameters", "Parameter", Node("type", "ArrayType", TypePart("element", "Token"),
                T("open", "["), T("close", "]")), T("name", "tokens", " ")), T("parameters", ","),
            Node("parameters", "Parameter", TypePart("type", "int", " /*🎸*/ "), T("name", "i", " ")),
            T("close", ")"), body);
        return Node("root", "Unit", header, TokenRecord(line, example), function, T("eof", "", "\r\n// final"));
    }

    private static void CheckRepair(Observation broken, SyntaxTree complete, string replacement)
    {
        var missing = broken.Events.Single(e => e.Token.Missing);
        var original = SyntaxTree.ParseGiveText(new SourceText(broken.Text, "Token.gv"));
        var span = TextSpan.FromBounds(missing.FullStart, missing.FullEnd);
        if (original.ToFullString() != broken.Text || !original.Diagnostics.Any(d => d.Span.Start == span.Start) ||
            new GiveCompilation([original]).Model != null)
            throw new Exception($"Expected an editor diagnostic at {span.Start}. {string.Join(" ", original.Diagnostics)}");
        var repaired = original.WithChanges([new(span, replacement)]);
        if (!repaired.Diagnostics.IsEmpty || repaired.ToFullString() != complete.ToFullString() ||
            !repaired.Tokens.Select(t => (t.Text, t.Span)).SequenceEqual(complete.Tokens.Select(t => (t.Text, t.Span))) ||
            original.ToFullString() != broken.Text)
            throw new Exception($"Repair of {missing.Token.Diagnostic} disagreed with a fresh document.");
    }

    public static Observation CheckShelf(Seed seed)
    {
        Part Field(string type, string name) =>
            Node("members", "Field", TypePart("type", type, " "), T("name", name, " "), T("semicolon", ";"));
        var template = Node("declarations", "Record", T("keyword", "record", "\n"), T("name", "Pair", " "),
            Node("typeParameters", "TypeParameters", T("open", "<"), Node("names", "Part", T("identifier", "L")),
                T("names", ","), Node("names", "Part", T("identifier", "R", " ")), T("close", ">")),
            T("open", "{", " "), Field("L", "left"), Field("R", "right"), T("close", "}", " "));
        var number = TypePart("arguments", "int");
        var inner = Node("arguments", "GenericType", T("identifier", "Pair"), T("open", "<"),
            number, T("arguments", ",", "", " "), number, T("close", ">"));
        var outer = Node("element", "GenericType", T("identifier", "Pair", " "), T("open", "<"),
            number, T("arguments", ",", "", " "), inner, T("close", ">", " "));
        var shelf = Node("declarations", "Record", T("keyword", "record", "\n"), T("name", "Shelf", " "),
            T("open", "{", " "), Node("members", "Field",
                Node("type", "ArrayType", outer, T("open", "["), T("close", "]")),
                T("name", "rows", " "), T("semicolon", ";")), T("close", "}", " "));
        var rows = Node("receiver", "Member", Name("receiver", "s", " "), T("dot", "."), T("name", "rows"));
        var index = Node("receiver", "Index", rows, T("open", "["), N("index", "0"), T("close", "]"));
        var right = Node("receiver", "Member", index, T("dot", "."), T("name", "right"));
        var read = Node("declarations", "Function", Visibility("private", "\n"), TypePart("result", "int", " "),
            T("name", "Read", " "), T("open", "("),
            Node("parameters", "Parameter", TypePart("type", "Shelf", "\r\n    "), T("name", "s", " ")),
            T("parameters", ","), T("close", ")"),
            ReturnBlock(Node("value", "Member", right, T("dot", "."), T("name", "left"))));
        var actual = Observation.Read(seed.Compare("Pilot.ShelfDocument"));
        actual.Check(Traverse(Node("root", "Unit", Header("Library"), template, shelf, read, T("eof", "", "\n"))),
            "Nested type arguments");
        var parsed = Reference.ParseDocument(actual, "Shelf.gv");
        if (!parsed.Root.UsesTrailingComma || parsed.Root.Types.Length != 2 ||
            parsed.Tokens.Any(t => t.Kind == TokenKind.ShiftRight))
            throw new Exception("Lost a type delimiter or final parameter comma.");
        Console.WriteLine($"PASS generic records, nested arguments, array member chain and final comma, {actual.Events.Length} visits.");
        return actual;
    }

    public static Observation[] CheckFixtures(Seed seed)
    {
        var source = File.ReadAllText("fixtures/Frontend.gv.txt");
        var scanner = File.ReadAllText("fixtures/Token.gv.txt");
        var results = new List<Observation>();
        for (int i = 0; i < 6; i++)
        {
            string line = (i == 0 ? source : scanner).Contains("\r\n") ? "\r\n" : "\n";
            var actual = Observation.Read(seed.Compare("Pilot.Fixture", i, line));
            actual.Check(Traverse(i == 0 ? UnitEntry(line) : TokenUnit(line, i)), $"Fixture {i}");
            results.Add(actual);
        }
        if (results[0].Text != source) throw new Exception("Entry document differs from fixtures/Frontend.gv.txt.");
        var record = results[1].Events.Single(e => e.Kind == "Record");
        if (scanner != results[1].Text[record.Start..record.End] + (scanner.Contains("\r\n") ? "\r\n" : "\n"))
            throw new Exception("Token declaration differs from fixtures/Token.gv.txt.");

        var browser = File.ReadAllText("../SelfHosting/WasmCompiler/Browser.gv");
        var lexer = File.ReadAllText("../SelfHosting/Lexer.gv");
        foreach (var (input, expected) in new (string, Func<string, Part>)[] { (browser, BrowserUnit), (lexer, LexerUnit) })
        {
            string line = input.Contains("\r\n") ? "\r\n" : "\n";
            var actual = Observation.Read(seed.Compare("Pilot.Fixture", results.Count, line));
            actual.Check(Traverse(expected(line)), $"Fixture {results.Count}");
            results.Add(actual);
        }
        if (results[6].Text != browser) throw new Exception("Browser entry differs from Browser.gv.");
        var token = results[7].Events.Single(e => e.Kind == "Record");
        if (!lexer.Contains(results[7].Text[token.Start..token.End], StringComparison.Ordinal))
            throw new Exception("Token declaration differs from Lexer.gv.");
        var compiled = Reference.ParseDocument(results[6], "Browser.gv");
        var lexical = Reference.ParseDocument(results[7], "Lexer.gv");
        if (compiled.Namespace != "Browser" || !compiled.Imports.SequenceEqual(["Playground"]) ||
            compiled.Root.Functions.Single().Name.Text != "main" || lexical.Namespace != "Frontend.Lexer" ||
            lexical.Root.Types.Single().Name.Text != "Token" ||
            !lexical.Root.Types.Single().Fields.Select(f => f.Name.Text).SequenceEqual(
                ["kind", "text", "start", "width", "leading", "fragment"]))
            throw new Exception("Parsed declarations disagree with the browser entry or lexer.");
        var entry = Reference.ParseDocument(results[0], "Frontend.gv");
        var unit = Reference.ParseDocument(results[1], "Token.gv");
        if (entry.Namespace != "Frontend" || !entry.Imports.SequenceEqual(["Frontend.Assemble", "Frontend.Parser"]) ||
            !entry.Root.Functions.Select(f => f.Name.Text).SequenceEqual(["Lex", "main"]) ||
            unit.Namespace != "Frontend.Assemble" || unit.Root.Types.Single().Name.Text != "Token" ||
            !unit.Root.Types.Single().Fields.Select(f => f.Name.Text).SequenceEqual(["kind", "text", "leadingStart", "start", "width"]) ||
            !unit.Root.Functions.Single().ParameterTypes.Select(t => t.Text).SequenceEqual(["Token[]", "int"]))
            throw new Exception("Parsed declarations disagree with the source fixtures.");
        // A valid modifier can still expose an invalid signature. Leave
        // that decision to the compiler and preserve its type location.
        var access = unit.Tokens.Single(t => t.Text == "private");
        var exposed = unit.WithChanges([new(access.Span, "internal")]);
        var array = exposed.ToFullString().IndexOf("Token[]", StringComparison.Ordinal);
        if (!exposed.Diagnostics.Any(d => d.Code == "GV4011" && d.Span == new TextSpan(array, 7)) ||
            new GiveCompilation([exposed]).Model != null)
            throw new Exception("Expected an owned array refusal on the exposed signature.");
        results[3].Check(results[1], "Repaired field");
        CheckRepair(results[2], unit, ";");
        CheckRepair(results[4], unit, "width");
        Console.WriteLine($"PASS both entry documents, both Token records, field and member repairs, {results.Sum(r => r.Events.Length)} visits.");
        return [.. results];
    }
}
