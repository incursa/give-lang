// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Independent expected occurrences. Nothing here reads the shape description
// or infers trivia from the generated output.
internal static partial class Oracle
{
    private static Part TypePart(string slot, string text, string leading = "") =>
        Node(slot, "TypeName", T("identifier", text, leading));

    private static Part Visibility(string value, string leading) =>
        Node("visibility", "Visibility", T("keyword", value, leading));

    private static Part Header(string name) =>
        Node("header", "Namespace", T("keyword", "namespace"),
            Node("parts", "Part", T("identifier", name, " ")), T("semicolon", ";"));

    private static Part Parameter(string type, string name) =>
        Node("parameters", "Parameter", TypePart("type", type), T("name", name, " "));

    private static Part ReturnBlock(Part value, string before = " ", string closing = " ") =>
        Node("body", "Block", T("open", "{", " "),
            Node("statements", "Return", T("keyword", "return", before), value, T("semicolon", ";")),
            T("close", "}", closing));

    private static Part Call(string slot, string name, Part argument, string leading = "") =>
        Node(slot, "Call", Name("callee", name, leading), T("open", "("), argument, T("close", ")"));

    private static Part SampleRecord(string literal) =>
        Node("declarations", "Record", T("keyword", "record", "\r\n/*🎸*/ "), T("name", "Foo", " "),
            T("open", "{", " "),
            Node("members", "Field", TypePart("type", "int", "\n    "), T("name", "value", " "), T("semicolon", ";")),
            Node("members", "Operation", T("keyword", "operation", "\n    "), TypePart("result", "int", " "),
                T("name", "Get", " "), T("open", "("), T("close", ")"),
                ReturnBlock(Node("value", "Binary",
                    Node("left", "Member", Name("receiver", "self", " "), T("dot", "."), T("name", "value")),
                    Op("+"), N("right", literal)))),
            T("close", "}", "\n"));

    private static Part Identity() =>
        Node("declarations", "Function", Visibility("private", "\n\n"), TypePart("result", "T", " "),
            T("name", "Id", " "),
            Node("typeParameters", "TypeParameters", T("open", "<"), Node("names", "Part", T("identifier", "T")),
                T("close", ">")), T("open", "("), Parameter("T", "x"), T("close", ")"),
            ReturnBlock(Name("value", "x", " ")));

    private static Part Demo(int example)
    {
        bool field = example == 2;
        var member = Node(field ? "arguments" : "callee", "Member",
            Call("receiver", "Foo", Name("arguments", "n")), T("dot", "."),
            T("name", field ? "value" : example == 4 ? "Missing" : "Get"));
        var argument = field ? member : Node("arguments", "Call", member, T("open", "("), T("close", ")"));
        var main = Node("declarations", "Function", Visibility("public", "\r\n\r\n"), TypePart("result", "int", " "),
            T("name", "main", " "), T("open", "("), Parameter("int", "n"), T("close", ")"),
            ReturnBlock(Call("value", "Id", argument, " "), "\n    ", "\r\n"));
        return Node("root", "Unit", Header("Demo"), SampleRecord(example == 1 ? "2" : "1"),
            Identity(), main, T("eof", "", "\r\n// end"));
    }

    public static Observation[] CheckDocuments(Seed seed)
    {
        var results = new List<Observation>();
        for (int i = 0; i < 5; i++)
        {
            var actual = Observation.Read(seed.Compare("Pilot.DemoTree", i));
            actual.Check(Traverse(Demo(i)), $"Document {i}");
            results.Add(actual);
        }
        results[3].Check(results[0], "Original document after edit");
        Console.WriteLine($"PASS {results.Count} document cases and {results.Sum(r => r.Events.Length)} visits.");
        return [.. results];
    }
}
