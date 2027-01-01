// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

// Keep the independent frontend in its own compilation. Only printed source
// crosses into it. The host compares observations after both programs finish.
internal static class FrontendComparison
{
    private readonly record struct Reduction(string Kind, int Start, int End, int Children);

    private static void CheckTokens(Seed frontend, Observation document)
    {
        using var lex = JsonDocument.Parse(frontend.Compare("Frontend.Lex", document.Text));
        var tokens = lex.RootElement.GetProperty("tokens");
        if (lex.RootElement.GetProperty("diagnostics").GetArrayLength() != 0)
            throw new Exception("Unexpected lexical diagnostics.");
        int index = 0;
        int offset = 0;
        foreach (var leaf in document.Events.Where(item => item.Kind == "Token"))
        {
            var row = tokens[index++];
            foreach (var trivia in row[4].EnumerateArray())
            {
                int width = trivia[2].GetInt32();
                if (trivia[1].GetInt32() != offset || trivia[3].GetString() != document.Text.Substring(offset, width))
                    throw new Exception($"Self-hosting trivia disagreed at {offset}.");
                offset += width;
            }
            if (offset != leaf.Start || row[1].GetInt32() != leaf.Start ||
                row[2].GetInt32() != leaf.End - leaf.Start || row[3].GetString() != leaf.Token.Text ||
                (row[0].GetString() == "EndOfFile") != (leaf.Slot == "eof"))
                throw new Exception($"Self-hosting token mismatch at {index - 1}.");
            offset = leaf.End;
        }
        if (index != tokens.GetArrayLength() || offset != document.Text.Length)
            throw new Exception("Incomplete self-hosting token walk.");
    }

    // Parser.gv reduces a named call without a separate callee and treats
    // a member invocation as one node. Align those conventions explicitly.
    private static List<Reduction> Expected(Seen[] events)
    {
        var children = Enumerable.Range(1, events.Length - 1).ToLookup(i => events[i].Parent);
        var rows = new List<Reduction>();
        int token = 0;
        int Walk(int i)
        {
            var node = events[i];
            // A missing final argument contributes no lexical token. The
            // parser reduces the preceding comma as a trailing separator.
            if (node.Kind == "Integer" && node.Slot == "arguments" &&
                events[children[i].Single()].Token.Missing && children[node.Parent].Last() == i + 2 &&
                events[i - 1].Token.Text == "," && events[i + 2].Token.Text == ")") return 0;
            if (node.Kind == "Token") { token++; return 0; }
            int start = token;
            int count = children[i].Sum(Walk);
            string? kind = node.Kind switch
            {
                "Visibility" or "TypeParameters" => null,
                "Part" => events[node.Parent].Kind == "TypeParameters" ? "Type" : null,
                "TypeName" or "GenericType" when events[node.Parent].Kind is "ArrayType" or "ArrayCreation" => null,
                "TypeName" or "ArrayType" or "GenericType" => "Type",
                "GenericCall" or "ArrayCreation" => "Call",
                "Record" => "Aggregate",
                "Field" => "FieldDecl",
                "Local" => "Let",
                "Comparison" => "Binary",
                "Name" or "Member" when node.Slot == "callee" => null,
                "Member" => "Field",
                "Call" when events[children[i].First()].Kind == "Member" => "MemberCall",
                _ => node.Kind
            };
            if (kind == null) return count;
            rows.Add(new(kind, start, token, count));
            return 1;
        }
        Walk(0);
        return rows;
    }

    internal static int CheckTree(Seed frontend, Observation document)
    {
        using var parsed = JsonDocument.Parse(frontend.Compare("Frontend.main", document.Text));
        if (!parsed.RootElement.TryGetProperty("nodes", out var nodes))
            throw new Exception($"Self-hosting parser refused a document. {parsed.RootElement}");
        var expected = Expected(document.Events);
        int i = 0;
        foreach (var row in nodes.EnumerateArray())
        {
            var actual = new Reduction(row[0].GetString()!, row[1].GetInt32(), row[2].GetInt32(), row[3].GetInt32());
            if (i >= expected.Count || actual != expected[i])
                throw new Exception($"Reduction {i} expected {expected.ElementAtOrDefault(i)}, got {actual}.");
            i++;
        }
        if (i != expected.Count) throw new Exception($"Missing reductions after {i}.");
        return i;
    }

    private static void CheckError(Seed frontend, Observation document)
    {
        var missing = document.Events.Single(item => item.Token.Missing);
        using var parsed = JsonDocument.Parse(frontend.Compare("Frontend.main", document.Text));
        var error = parsed.RootElement;
        if (!error.TryGetProperty("error", out _) || error.GetProperty("start").GetInt32() != missing.FullStart ||
            error.GetProperty("width").GetInt32() != 1)
            throw new Exception($"Wrong self-hosting failure for {missing.Token.Diagnostic}. {error}");
        if (missing.Token.Skipped == "") return;
        using var lex = JsonDocument.Parse(frontend.Compare("Frontend.Lex", document.Text));
        var issue = lex.RootElement.GetProperty("diagnostics").EnumerateArray().Single();
        if (issue[0].GetString() != "MS1001" || issue[1].GetInt32() != missing.FullStart || issue[2].GetInt32() != 1)
            throw new Exception($"Lost the skipped token. {issue}");
    }

    public static void Check(Observation demo, Observation[] fixtures, Observation shelf)
    {
        var frontend = new Seed(["../../examples/collections/Stack.gv", "../TypesBcl/ScalarText/Positions.gv",
            "../SelfHosting/Lexer.gv", "../SelfHosting/Assemble.gv", "../SelfHosting/Parser.gv",
            "../SelfHosting/Frontend.gv"], "Frontend.Lex", "Frontend.main");
        int reductions = 0;
        foreach (var sample in new[] { demo, fixtures[0], fixtures[1], fixtures[6], fixtures[7], shelf })
        {
            CheckTokens(frontend, sample);
            reductions += CheckTree(frontend, sample);
        }
        CheckError(frontend, fixtures[2]);
        CheckError(frontend, fixtures[4]);
        Console.WriteLine($"PASS self-hosting lexer, {reductions} parser reductions and two failure locations.");
    }
}
