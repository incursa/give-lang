// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;

internal static class TextChecks
{
    private static Activity Text(int id, string value) =>
        new(id, Form.Constant, "Text", "text", [], [], []) { Text = value };
    private static Activity Int(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);

    private static void Assert(bool condition, string claim)
    {
        if (!condition) throw new Exception(claim);
    }

    private static void Reject(Action action, string claim)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + claim);
    }

    public static void Run()
    {
        const string sample = "\uFEFFA💡e\u0301\0\"\\\r\n";
        foreach (var s in new[] { "", "é", "e\u0301", sample, "\uFFFD" })
        {
            var p = new ScalarPlan(Plan.Create([Text(1, s)], 1));
            var q = ScalarPlan.Read(Encoding.UTF8.GetBytes(p.Write()));
            Assert(q.Version == "give.scalar.v9" && q.TextBytes == Encoding.UTF8.GetByteCount(s) &&
                p.Write() == q.Write() && Equals(ScalarRunner.RunChecked(q), s) && Equals(ScalarRunner.Run(q, null), s),
                "Text spelling, version or execution changed");
        }
        var body = Plan.Create([Int(1, 0), Text(2, "dormant"), Text(3, sample) with { Guards = [1] },
            Text(4, sample) with { Guards = [-1] }, new(5, Form.Select, "Select", "text", [1, 3, 4], [], [])], 5);
        var plan = new ScalarPlan(body);
        Assert(body.ReachableSlots() is [1, 3, 4, 5] && body.TextBytes == 7 + 2 * Encoding.UTF8.GetByteCount(sample),
            "Occurrence accounting depends on value identity or demand");
        var trace = ScalarRunner.Trace(plan);
        Assert(trace.Failure == null && trace.Events.All(e => e.Slot is not (2 or 3)), "Dormant text ran");
        Assert(Equals(ScalarRunner.RunChecked(plan), sample) && Equals(ScalarRunner.Run(plan, null), sample),
            "The selected value lost its exact spelling");
        // Replay quotes unsafe text, including copies through Select. Check
        // its reversible short preview separately from execution and demand.
        var preview = $"{sample.Length} UTF-16 units · {System.Text.Json.JsonSerializer.Serialize(sample)}";
        Assert(trace.Events.Any(e => e.Slot == 4 && e.Operation == "Text" && e.Value == preview) &&
            trace.Events.Any(e => e.Slot == 5 && e.Value == preview), "Trace lost the selected text preview");

        foreach (var invalid in new[] {
            Text(2, "\uD800"), Text(2, "\uDC00"), Text(2, "x") with { Literal = 0 },
            Text(2, "") with { Name = "Const" }, Text(2, "") with { Type = "bytes" },
            Text(2, "") with { Inputs = [1] }, Text(2, "") with { Form = Form.Apply },
            Text(2, "") with { Effect = Effect.Read }, Text(2, "") with { Guards = [2] },
            Int(2, 0) with { Text = "extra" } })
            Reject(() => Plan.Create([Int(1, 0), invalid], 1), "invalid dormant text");

        string json = plan.Write();
        foreach (string mutation in new[] {
            json.Replace("scalar.v9", "scalar.v8"), json.Replace("computation.v3", "computation.v1"),
            json.Replace("dormant", @"\uD800"), json.Replace("dormant", @"\uDC00"),
            json.Replace("\"text\":\"dormant\"", "\"text\":null"),
            json.Replace("\"text\":\"dormant\"", "\"text\":\"x\",\"text\":\"y\""),
            json.Replace("\"literal\":0", "\"literal\":0,\"text\":null") })
        {
            Assert(mutation != json, "Stale mutation");
            Reject(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(mutation)), "malformed text document");
        }
        var bad = Encoding.UTF8.GetBytes(json);
        bad[bad.AsSpan().IndexOf("dormant"u8)] = 0xff;
        Reject(() => ScalarPlan.Read(bad), "invalid UTF-8 in unused text");

        var first = new ScalarPlan(Plan.Create([Text(1, "hello")], 1));
        var next = new ScalarPlan(Plan.Create([new(1, Form.Argument, "Parameter", "text", [], [], [], Literal: 0),
            new(2, Form.Apply, "Length", "int", [1], [], [])], 2));
        var parts = ScalarComposition.Create([new("Start", first), new("Count", next)], [new("Measure", ["Start", "Count"])]);
        Assert(parts.Version == "give.composition.v3" && parts.TextBytes == 5 && next.Version == "give.scalar.v1",
            "Only the containing composition should require a newer schema");
        var root = Plan.Create([new(1, Form.Apply, "scalar.Measure", "int", [], [], [])], 1);
        var app = new EntryPackage([new("Test.Main", root)], ["Test.Main"], library: parts);
        var read = EntryPackage.Read(app.Write());
        var run = new EntryRunner(read.Link(["Test.Main"], [])["Test.Main"], (_, _) => throw new Exception("No host"));
        Assert(read.Version == "give.entries.v4" && read.TextBytes == 5 && read.Write().SequenceEqual(app.Write()) &&
            run.Run([]).Equals(5) && run.RunChecked([]).Equals(5), "Linked constant lost");
        var imported = JsonNode.Parse(app.Write())!;
        imported["schema"] = "give.entries.v2";
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(imported.ToJsonString())), "downgraded entry schema");
        imported["schema"] = app.Version;
        imported["library"]!["schema"] = "give.composition.v1";
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(imported.ToJsonString())), "downgraded library schema");

        // An ordered predecessor must settle even when the payload has no inputs.
        var delayed = Plan.Create([Int(1, 1), Int(2, 0), new(3, Form.Apply, "Div", "int", [1, 2], [], []),
            Text(4, "not reached") with { After = [3] }], 4);
        var failed = ScalarRunner.Trace(new(delayed));
        Assert(failed.Failure == ScalarFailure.DivisionByZero, "Text ignored its predecessor");
        var local = new EntryPackage([new("Test.Main", body)], ["Test.Main"]);
        var replay = new EntryRunner(EntryPackage.Read(local.Write()).Link(["Test.Main"], [])["Test.Main"], (_, _) => throw new Exception());
        Assert(replay.Run([]).Equals(sample) && replay.RunChecked([]).Equals(sample), "Entry result mismatch");

        string full = new('é', 524288);
        var boundary = Plan.Create([Text(1, full), Text(2, "")], 1);
        Assert(boundary.TextBytes == 1048576, "Exact text budget rejected");
        var scalar = new ScalarPlan(boundary);
        Assert(ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write())).TextBytes == 1048576, "Large scalar round trip");
        Reject(() => Plan.Create([Text(1, full), Text(2, "x")], 1), "over-limit dormant byte");
        Reject(() => Plan.Create([Text(1, full + "x")], 1), "one oversized occurrence");
        var eight = Enumerable.Range(0, 8).Select(i => new NamedPlan("Test.Body" + i, boundary)).ToArray();
        Assert(new EntryPackage([.. eight], ["Test.Body0"]).TextBytes == 8388608, "Shared definitions counted incorrectly");
        Reject(() => new EntryPackage([.. eight, new("Test.Extra", first.Body)], ["Test.Body0"]), "unused extra definition");
        Reject(() => new EntryPackage([.. eight], ["Test.Body0"], library: parts), "unreferenced linked bytes");
        var eightParts = eight.Select(e => new ScalarPart(e.Name, scalar)).ToArray();
        Reject(() => ScalarComposition.Create([.. eightParts, new("Test.Extra", first)], [new("Only", ["Test.Body0"])]),
            "over-budget composition");
        Console.WriteLine("PASS typed text constants, strict Unicode, guards, prerequisites, mixed schemas and shared byte limits");
    }
}
