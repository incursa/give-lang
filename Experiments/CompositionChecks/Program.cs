// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;

internal static class Program
{
    private static int rejected;

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { rejected++; return; }
        throw new InvalidOperationException("Invalid composition accepted.");
    }

    private static Activity Arg(string type = "int") => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
    private static Activity Int(int slot, int n) => new(slot, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Call(int slot, string name, string type, params int[] ids) =>
        new(slot, Form.Apply, name, type, [.. ids], [], []);
    private static ScalarPlan Body(params Activity[] activities) => new(Plan.Create([.. activities], activities.Length));
    private static ScalarComposition Read(string wire) => ScalarComposition.Read(Encoding.UTF8.GetBytes(wire));

    private static ScalarComposition RoundTrip(ImmutableArray<ScalarPart> parts, ImmutableArray<ScalarEntry> entries)
    {
        var wire = ScalarComposition.Create(parts, entries).Write();
        var copy = Read(wire);
        Check(wire == copy.Write(), "Round trip");
        Check(wire == ScalarComposition.Create([.. parts.Reverse()], [.. entries.Reverse()]).Write(), "Canonical order");
        return copy;
    }

    public static void Main()
    {
        Shared();
        Boundaries();
        Invalid();
        Console.WriteLine($"PASS composition, 100 shared routes, checked and proof-guided, failure and ownership, {rejected} rejections");
    }

    private static void Shared()
    {
        // One full-size body referenced many times. Every call gets a new frame.
        List<Activity> chain = [Arg(), Int(2, 1), Call(3, "Add", "int", 1, 2)];
        for (int slot = 4; slot <= 256; slot++)
            chain.Add(Call(slot, "Copy", "int", slot - 1));
        var increment = Body([.. chain]);
        var routes = Enumerable.Range(0, 100).Select(i =>
            new ScalarEntry($"Api.R{i}", ["Codec.Read", .. Enumerable.Repeat("Math.Step", i % 62 + 1), "Codec.Write"]));
        var graph = RoundTrip([
            new("Codec.Read", Body(Arg("text"), Call(2, "ParseInt", "int", 1))),
            new("Math.Step", increment),
            new("Codec.Write", Body(Arg(), Call(2, "FormatInt", "text", 1)))
        ], [.. routes]);
        Check(graph.Parts.Count == 3 && graph.Entries.Count == 100, "Sharing");
        Check(graph.Input("Api.R0") == "text" && graph.Output("Api.R99") == "text", "Signatures");
        var step = graph.Parts["Math.Step"];
        Parallel.For(0, 100, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var entry = $"Api.R{i}";
            string expected = (i + i % 62 + 1).ToString();
            Check(CompositionRunner.Run(graph, entry, i.ToString()).Equals(expected), "Result isolation");
            Check(CompositionRunner.RunChecked(graph, entry, i.ToString()).Equals(expected), "Strict execution");
            Check(ReferenceEquals(step.Proof, graph.Parts[graph.Entry(entry).Calls[1]].Proof), "Shared proof");
        });
        Check(graph.Summary("Math.Step") == new ScalarPartSummary("int", "int", 256, 1, 0), "Caller-independent range");
        Check(graph.Entry("Api.R61").Calls.Length == 64, "Call limit");
        Fault<OverflowException>(graph, "Api.R1", "2147483646", "Math.Step", 2);
        Check(CompositionRunner.Run(graph, "Api.R1", "4").Equals("6"), "Later call after failure");
    }

    private static void Fault<T>(ScalarComposition graph, string entry, object? value, string part, int ordinal)
        where T : Exception
    {
        foreach (bool strict in new[] { true, false })
        {
            try
            {
                _ = strict ? CompositionRunner.RunChecked(graph, entry, value) : CompositionRunner.Run(graph, entry, value);
            }
            catch (CompositionException ex) when (ex.Entry == entry && ex.Part == part && ex.Ordinal == ordinal &&
                ex.InnerException is T && ex.GetBaseException() is T) { continue; }
            throw new InvalidOperationException("Incorrect call failure.");
        }
    }

    private static void Boundaries()
    {
        var graph = RoundTrip([
            new("A.Answer", Body(Int(1, 20), Call(2, "Add", "int", 1, 1))),
            new("A.Zero", Body(Arg(), Int(2, 0))),
            new("B.Fail", Body(Arg(), Int(2, 0), Call(3, "Div", "int", 1, 2))),
            new("B.Bytes", Body(Arg("bytes"))),
            new("B.Lines", Body(Arg("lines"))),
            new("B.Option", Body(Arg(), Int(2, 1), Call(3, "PublishOption", "option.int", 2, 1))),
            new("C.Encode", Body(Arg("text"), Call(2, "Utf8", "bytes", 1))),
            new("C.Decode", Body(Arg("bytes"), Call(2, "DecodeUtf8", "text", 1)))
        ], [
            new("A", ["A.Answer", "B.Option"]),
            new("B", ["A.Answer", "B.Fail", "A.Zero"]),
            new("Bytes", ["B.Bytes", "B.Bytes"]),
            new("Lines", ["B.Lines", "B.Lines"]),
            new("Unicode", ["C.Encode", "B.Bytes", "C.Decode"])
        ]);
        Check(graph.Input("A") == null && graph.Output("A") == "option.int", "Terminal publication");
        Check(graph.Summary("A.Answer") == new ScalarPartSummary(null, "int", 2, 1, 1), "Static proof");
        Check(CompositionRunner.Run(graph, "A").Equals(new PublishedOption(true, 40)), "Outcome");
        Check(CompositionRunner.Run(graph, "Unicode", "𝟜é").Equals("𝟜é"), "Unicode");
        byte[] bytes = [1, 2];
        string[] lines = ["first"];
        ((byte[])CompositionRunner.Run(graph, "Bytes", bytes))[0] = 10;
        ((string[])CompositionRunner.Run(graph, "Lines", lines))[0] = "second";
        Check(bytes[0] == 1 && lines[0] == "first", "Owned snapshots");
        Fault<DivideByZeroException>(graph, "B", null, "B.Fail", 1);
        Fault<InvalidDataException>(graph, "A", 5, "A.Answer", 0);
        Fault<InvalidDataException>(graph, "Bytes", lines, "B.Bytes", 0);
        Reject(() => CompositionRunner.Run(graph, "a"));
        Reject(() => graph.Summary("Bytes"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { CompositionRunner.Run(graph, "B", token: stop.Token); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { return; }
        throw new InvalidOperationException("Lost caller cancellation.");
    }

    private static void Invalid()
    {
        var identity = Body(Arg());
        var inc = Body(Arg(), Int(2, 1), Call(3, "Add", "int", 1, 2));
        ScalarEntry first = new("Entry", ["Value"]);
        ScalarPart part = new("Value", identity);
        foreach (string name in new[] { "", ".X", "X.", "X..Y", "a b", "X.0", "é", "0A", new string('a', 201), null! })
        {
            Reject(() => ScalarComposition.Create([part, new(name, inc)], [first]));
            Reject(() => ScalarComposition.Create([part], [first, new(name, ["Value"])]));
        }
        Reject(() => ScalarComposition.Create([part, part], [first]));
        Reject(() => ScalarComposition.Create([part], [first, first]));
        Reject(() => ScalarComposition.Create([], [first]));
        Reject(() => ScalarComposition.Create([part], default));
        Reject(() => ScalarComposition.Create([part], [new("A", [])]));
        Reject(() => ScalarComposition.Create([part], [new("A", [.. Enumerable.Repeat("Value", 65)])]));
        Reject(() => ScalarComposition.Create([part, new("Other", Body(Int(1, 2)))], [new("A", ["Value", "Other"])]));
        Reject(() => ScalarComposition.Create([part, new("Other", Body(Arg("long")))], [new("A", ["Value", "Other"])]));
        Reject(() => ScalarComposition.Create([part], [first, new("unused", ["Entry"])]));
        Reject(() => ScalarComposition.Create([part], [first, new("unused", [null!])]));
        Reject(() => ScalarComposition.Read(new byte[ScalarComposition.MaxBytes + 1]));

        var entries = Enumerable.Range(0, 257).Select(i => new ScalarEntry($"E{i}", ["Value"])).ToImmutableArray();
        var parts = Enumerable.Range(0, 256).Select(i => new ScalarPart($"V{i}", identity)).Prepend(part).ToImmutableArray();
        Reject(() => ScalarComposition.Create(parts, [first]));
        Reject(() => ScalarComposition.Create([part], entries));
        RoundTrip(parts[..256], entries[..256]);

        var wire = ScalarComposition.Create([part, new("Other", inc)], [first, new("Unused", ["Other"])]).Write();
        foreach (string bad in new[] { "null", "{}", "[]", wire[..^1], wire + "x",
            wire.Replace("give.composition.v1", "give.composition.v2"),
            wire.Replace("\"Add\"", "\"Unknown\""), wire.Replace("\"pure\"", "\"read\""),
            wire.Replace("\"schema\":", "\"injected\":0,\"schema\":"),
            wire.Replace("\"parts\":", "\"parts\":[],\"parts\":"),
            wire.Replace("\"calls\":", "\"calls\":[],\"calls\":"),
            wire.Replace("\"Entry\"", "\"\\ud800\"") })
            Reject(() => Read(bad));
        foreach (string key in new[] { "parts", "entries" })
        {
            var node = JsonNode.Parse(wire)!;
            node[key]![1] = null;
            Reject(() => Read(node.ToJsonString()));
        }
    }
}
