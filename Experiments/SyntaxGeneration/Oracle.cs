// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

internal sealed record Lexeme(string Text, string Leading = "", string Trailing = "",
    string Skipped = "", bool Missing = false, string Diagnostic = "")
{
    public static readonly Lexeme Empty = new("");
}

internal sealed record Seen(int Parent, int Ordinal, string Slot, string Kind, Lexeme Token,
    int FullStart, int Start, int End, int FullEnd);

internal sealed record Observation(string Text, Seen[] Events)
{
    public static Observation Read(string report)
    {
        int at = 0;
        int Number()
        {
            int end = report.IndexOf(':', at);
            int value = int.Parse(report.AsSpan(at, end - at), CultureInfo.InvariantCulture);
            at = end + 1;
            return value;
        }
        string Field()
        {
            int length = Number();
            var value = report.Substring(at, length);
            at += length;
            return value;
        }
        var text = Field();
        var events = new List<Seen>();
        while (at < report.Length)
        {
            int parent = Number(), ordinal = Number(), fullStart = Number(), start = Number();
            int end = Number(), fullEnd = Number();
            bool missing = Number() switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };
            string slot = Field(), kind = Field(), leading = Field(), skipped = Field();
            var token = new Lexeme(Field(), leading, Field(), skipped, missing, Field());
            events.Add(new(parent, ordinal, slot, kind, token, fullStart, start, end, fullEnd));
        }
        return new(text, [.. events]);
    }

    public void Check(Observation expected, string label)
    {
        if (Text != expected.Text) throw new Exception($"{label} expected '{expected.Text}', got '{Text}'");
        if (Events.Length != expected.Events.Length)
            throw new InvalidDataException($"{label} expected {expected.Events.Length} visits, got {Events.Length}.");
        for (int i = 0; i < Events.Length; i++)
        {
            if (Events[i] != expected.Events[i])
                throw new InvalidDataException($"{label} visit {i} expected {expected.Events[i]}, got {Events[i]}.");
        }
    }
}

// Hand-authored child lists and spelling. The oracle has no schema, generation,
// precedence or repair logic. It measures strings in the host's UTF-16 units.
internal static partial class Oracle
{
    private sealed record Part(string Slot, string Kind, Lexeme Token, params Part[] Children);

    private static Part Node(string slot, string kind, params Part[] children) => new(slot, kind, Lexeme.Empty, children);
    private static Part T(string slot, string text, string leading = "", string trailing = "") =>
        new(slot, "Token", new(text, leading, trailing));
    private static Part Name(string slot, string value, string leading = "") =>
        Node(slot, "Name", T("identifier", value, leading));
    private static Part N(string slot, string n) => Node(slot, "Integer", T("literal", n));
    private static Part Group(string slot, Part value) =>
        Node(slot, "Group", T("open", "("), value, T("close", ")"));
    private static Part Op(string op) => T("operatorToken", op, " ", " ");
    private static Part Empty(string slot) => Node(slot, "Call", Name("callee", "f"), T("open", "("), T("close", ")"));

    private static Part Pair(bool trivia, string second) => Node("root", "Call",
        Name("callee", "f", trivia ? "// 🎸\r\n" : ""), T("open", "("),
        Name("arguments", "x", trivia ? "/*a*/" : ""), T("arguments", ",", "", trivia ? " // b\n" : " "),
        Name("arguments", second, trivia ? "/*a*/" : ""), T("close", ")", "", trivia ? "\r\n" : ""));

    private static Part Expected(int example) => example switch
    {
        0 => Empty("root"),
        1 => Pair(false, "x"),
        2 => Pair(false, "later"),
        3 => Pair(true, "x"),
        4 => Pair(true, "later"),
        5 => Node("root", "Call", Name("callee", "f"), T("open", "("), Name("arguments", "x"),
            new Part("close", "Token", new("", " /*🎸*/", "\r\n", "@@", true, "missing close"))),
        6 => Node("root", "Call", Name("callee", "f"), T("open", "("), Name("arguments", "x"), T("close", ")")),
        7 => Group("root", Group("value", Name("value", "n"))),
        8 => Node("root", "Call", Empty("callee"), T("open", "("), Name("arguments", "x"), T("close", ")")),
        9 => Node("root", "Call",
            Group("callee", Node("value", "Binary", Name("left", "f"), Op("+"), Name("right", "g"))),
            T("open", "("), T("close", ")")),
        10 or 14 => Node("root", "Binary",
            Group("left", Node("value", "Binary", N("left", "2"), Op("+"), N("right", "3"))),
            Op("*"), N("right", "4")),
        11 => Node("root", "Binary", N("left", "2147483647"), Op("+"),
            Group("right", Node("value", "Binary", N("left", "1"), Op("-"), N("right", "1")))),
        12 => Node("root", "Binary", N("left", "9"), Op("-"),
            Group("right", Node("value", "Binary", N("left", "4"), Op("-"), N("right", "1")))),
        13 => Node("root", "Binary", N("left", "1"), Op("+"),
            Group("right", Node("value", "Binary", N("left", "2"), Op("+"), N("right", "3")))),
        15 or 16 => Node("root", "Call", Name("callee", "f"), T("open", "("), Name("arguments", "x"),
            new Part("arguments", "Token", new("", " /*🎸*/", " ", "@", true, "missing comma")),
            Name("arguments", example == 15 ? "x" : "after"), T("close", ")")),
        17 => Node("root", "Call", Name("callee", "f"), T("open", "("), Name("arguments", "x"),
            T("arguments", ",", " /*🎸*/", " "), Name("arguments", "x"), T("close", ")")),
        18 => Node("root", "Call", Name("callee", "f"), T("open", "("),
            Node("arguments", "Name", new Part("identifier", "Token", new("", "\t", "", "", true, "missing identifier"))),
            T("arguments", ",", "", " "), Name("arguments", "x"), T("close", ")")),
        19 => Node("root", "Call", Name("callee", "f"), T("open", "("), T("close", ")", "", " // eof")),
        20 => Node("root", "Name", new Part("identifier", "Token", new("longer", "  ", "\r", "@", false, "skipped input"))),
        21 => Node("root", "Block", T("open", "{"), T("close", "}")),
        22 => Node("root", "Block", T("open", "{"),
            Node("statements", "Return", T("keyword", "return", "\r\n/*🎸*/ ", " "),
                Expected(10) with { Slot = "value" }, T("semicolon", ";")), T("close", "}", "\n")),
        23 => Node("root", "Block", T("open", "{"),
            Node("statements", "Return", T("keyword", "return", "", " "), Name("value", "x"), T("semicolon", ";")),
            new Part("close", "Token", new("", " ", "\r\n", "@", true, "missing close"))),
        24 => Node("root", "Block", T("open", "{"),
            Node("statements", "Return", T("keyword", "return"), Name("value", "x", " "), T("semicolon", ";")),
            Node("statements", "Return", T("keyword", "return"), Name("value", "later", " "), T("semicolon", ";")),
            T("close", "}")),
        25 => Node("root", "Member", Group("receiver", Node("value", "Binary",
            Name("left", "x"), Op("+"), Name("right", "y"))), T("dot", "."), T("name", "value")),
        26 => Node("root", "Index", Group("receiver", Node("value", "Binary",
            Name("left", "x"), Op("+"), Name("right", "y"))), T("open", "["), N("index", "0"), T("close", "]")),
        27 or 28 or 29 or 30 => Node("root", "Call", Name("callee", "f"), T("open", "(", "", example == 29 ? "\r" : ""),
            Name("arguments", "x", example == 27 ? "/*a\r\nb*/" : ""), T("arguments", ","),
            T("close", ")", example == 28 ? "\n" : "")),
        31 => Node("root", "Call", Name("callee", "f"), T("open", "("),
            Node("arguments", "Call", Name("callee", "g"), T("open", "(", "", "\n"),
                Name("arguments", "x"), T("close", ")")), T("arguments", ","), T("close", ")")),
        _ => throw new ArgumentOutOfRangeException(nameof(example))
    };

    private static Observation Traverse(Part root)
    {
        var text = new StringBuilder();
        var events = new List<Seen>();
        int Walk(Part part, int parent, int ordinal)
        {
            int at = events.Count, fullStart = text.Length;
            var token = part.Token;
            int start = fullStart + token.Leading.Length + token.Skipped.Length;
            int end = start + token.Text.Length;
            events.Add(new(parent, ordinal, part.Slot, part.Kind, token, fullStart, start, end, 0));
            text.Append(token.Leading).Append(token.Skipped).Append(token.Text).Append(token.Trailing);
            for (int i = 0; i < part.Children.Length; i++)
            {
                var child = events[Walk(part.Children[i], at, i)];
                if (i == 0) start = child.Start;
                end = child.End;
            }
            events[at] = events[at] with { Start = start, End = end, FullEnd = text.Length };
            return at;
        }
        Walk(root, -1, 0);
        return new(text.ToString(), [.. events]);
    }

    public static Observation[] Check(Seed seed)
    {
        var results = new List<Observation>();
        for (int i = 0; i <= 31; i++)
        {
            var actual = Observation.Read(seed.Compare("Pilot.Inspect", i));
            actual.Check(Traverse(Expected(i)), $"Example {i}");
            results.Add(actual);
        }
        foreach (var (old, edit) in new[] { (3, 4), (5, 6) })
        {
            var snapshots = seed.Compare("Pilot.Snapshots", old == 5);
            if (snapshots != $"{results[edit].Text.Length}:{results[edit].Text}{results[old].Text}")
                throw new Exception("An edit changed an earlier tree.");
        }
        if (seed.Compare("Pilot.Boundary") != "return n") throw new Exception("Joined keyword and name.");
        Console.WriteLine($"PASS {results.Count} structural cases, {results.Sum(r => r.Events.Length)} visits, two snapshots and boundary.");
        return [.. results];
    }

    public static void CheckOptional(Seed seed)
    {
        static Part Prefix(string word) =>
            Node("root", "Name", Name("prefix", word), T("identifier", "x", " "));

        foreach (bool present in new[] { false, true })
        foreach (bool edit in new[] { false, true })
        {
            var actual = Observation.Read(seed.Compare("Pilot.PrefixCase", present, edit));
            var expected = present ? Prefix(edit ? "newName" : "old") : Name("root", edit ? "newName" : "x");
            actual.Check(Traverse(expected), $"Optional prefix (present={present}, edit={edit})");
        }
        var omitted = Observation.Read(seed.Compare("Pilot.Omitted"));
        var original = Traverse(Prefix("old"));
        if (omitted.Text != original.Text) throw new Exception("Mutation changed the printed control.");
        try
        {
            omitted.Check(original, "Omitted prefix");
            throw new Exception("The comparison missed the omitted child.");
        }
        catch (InvalidDataException) when (omitted.Events.Length == original.Events.Length - 2)
        {
            Console.WriteLine("PASS four optional-slot cases and omitted-subtree detection with unchanged text.");
        }
    }
}
