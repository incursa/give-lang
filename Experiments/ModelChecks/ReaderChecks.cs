// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;

internal static class ReaderChecks
{
    private const string Entry = "Meter.Read";
    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static readonly Activity Increment = new(2, Form.Constant, "Const", "int", [], [1], [], Literal: 1);
    private static readonly Activity Sum = new(3, Form.Apply, "Add", "int", [1, 2], [1], []);
    private static readonly Activity Choice = new(4, Form.Select, "Select", "int", [1, 3, 1], [], []);

    private static void Reject(Action action, string reason, bool rawJson = false)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (JsonException) when (rawJson) { return; }
        throw new Exception("Accepted " + reason);
    }

    internal static void Run()
    {
        var body = Plan.Create([Input, Increment, Sum, Choice], 4);
        var model = new EntryPackage([new(Entry, body)], [Entry]);
        var encoded = new TransformPlan(model).Write();
        var decoded = TransformPlan.Read(encoded);
        var runner = new EntryRunner(decoded.Package.Link([Entry], [])[Entry], (_, _) => throw new Exception());
        if (runner.Run([7]) is not 8 || runner.RunChecked([0]) is not 0 ||
            !encoded.SequenceEqual(decoded.Write()))
            throw new Exception("Independent transform changed.");

        // Structural verification must cover dormant slots before the
        // enclosing package checks operation signatures or chooses a root.
        foreach (var bad in new[]
        {
            Sum with { Id = 4 }, Sum with { Inputs = [1, 3] }, Sum with { Guards = [] },
            Sum with { Guards = [int.MinValue] }, Sum with { After = [1, 1] },
            Sum with { After = [3] }, Sum with { Effect = (Effect)42 }, Sum with { Form = (Form)42 },
            Sum with { Resource = "meter" }, Sum with { Groups = ["zone"] }
        }) Reject(() => Plan.Create([Input, Increment, bad], 1), "dormant dependency or effect");

        foreach (var bad in new[]
        {
            Sum with { Inputs = [1] }, Sum with { Type = "long" }, Sum with { Name = "call.Missing.Body" },
            Sum with { Effect = Effect.Read }, Sum with { Name = "Unknown" }
        })
        {
            var hidden = new NamedPlan("Meter.Unused", Plan.Create([Input, Increment, bad], 1));
            Reject(() => new EntryPackage([.. model.Definitions, hidden], [Entry]), "invalid private definition");
        }

        void Mutate(string reason, Action<JsonNode> edit)
        {
            var wire = JsonNode.Parse(encoded)!;
            edit(wire["package"]!["bodies"]![0]!["exports"]![0]!["plan"]!);
            Reject(() => TransformPlan.Read(JsonSerializer.SerializeToUtf8Bytes(wire)), reason);
        }
        Mutate("stale result", p => p["result"] = 1);
        Mutate("extra completion", p => p["roots"]!.AsArray().Add(3));
        Mutate("stale predecessor", p => p["steps"]![3]!["previous"] = 2);
        Mutate("changed polarity", p => p["steps"]![2]!["activity"]!["guards"]![0] = -1);
        Mutate("forward reference", p => p["steps"]![2]!["activity"]!["inputs"]![1] = 4);
        Mutate("null occurrence", p => p["steps"]![1] = null);
        Mutate("forged proof", p => p["steps"]![2]!["activity"]!["proven"] = true);
        Mutate("invented source association", p => p["steps"]![2]!["source"] = 42);
        Mutate("injected demand", p => p["requiredArguments"] = new JsonArray());

        Identifiers();
        Documents(body, encoded);
        Catalog(model);
        Console.WriteLine("PASS independent transform, dormant definitions, untrusted metadata, Unicode and catalog framing");
    }

    private static void Identifiers()
    {
        var write = new Activity(2, Form.Apply, "host.Save", "int", [1], [], [], Effect.Ordered, "disk-\uD83D\uDCE6");
        var plan = Plan.Create([Input, write], 1);
        var roundTrip = EntryPackage.Read(new EntryPackage([new(Entry, plan)], [Entry]).Write());
        if (roundTrip.Analyze(Entry).Requirements.Single().Resource != write.Resource)
            throw new Exception("Ordered receiver identity changed.");
        foreach (string bad in new[] { "bad\uD800", "\uDC00", "\uD800bad" })
        {
            Reject(() => Plan.Create([Input, write with { Name = bad }], 1), "unpaired operation name");
            Reject(() => Plan.Create([Input, write with { Type = bad }], 1), "unpaired type name");
            Reject(() => Plan.Create([Input, write with { Resource = bad }], 1), "unpaired receiver");
            Reject(() => PlanDocument.Write([new(bad, plan)]), "unpaired export name");
        }
    }

    private static void Documents(Plan body, byte[] encoded)
    {
        string original = PlanDocument.Write([new(Entry, body)]);
        foreach (var broken in new[]
        {
            original[..^1], original.Replace("\"pure\"", "\"Pure\""),
            original.Replace("\"apply\"", "\"apply, select\""),
            original.Replace("\"schema\":", "\"schema\":\"duplicate\",\"schema\":"),
            original.Replace("\"Add\"", "\"\\uD800\"")
        })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(broken);
            // Raw readers leave JSON diagnostics to the enclosing profile.
            Reject(() => PlanDocument.Read(bytes), "malformed plan", rawJson: true);
            Reject(() => PlanDocument.ReadGeneric(bytes), "malformed legacy plan", rawJson: true);
        }
        var scalar = new ScalarPlan(body).Write().Replace("\"Add\"", "\"\\uD800\"");
        try
        {
            ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar));
            throw new Exception("Accepted an invalid escaped operation.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("Malformed scalar document", StringComparison.Ordinal)) { }
        var corrupt = encoded.ToArray();
        corrupt[corrupt.AsSpan().IndexOf("Add"u8)] = 0xff;
        Reject(() => TransformPlan.Read(corrupt), "invalid UTF-8 inside the nested body");
        var record = new TransformPlan(TransformPlan.Read(encoded).Package, "record.Meter.reading.int");
        var invalid = Encoding.UTF8.GetString(record.Write()).Replace("reading", @"\uD800");
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(invalid)), "invalid escaped input label");
    }

    private static void Catalog(EntryPackage package)
    {
        using var stream = new MemoryStream();
        EntryCatalog.Write([package], stream);
        var bytes = stream.ToArray();
        // Every truncation, including a partial count or length word, is
        // malformed data. No partially verified family can be loaded.
        for (int end = 0; end < bytes.Length; end++)
            Reject(() => EntryCatalog.Read(new MemoryStream(bytes, 0, end, false)), "truncated catalog at " + end);
        Reject(() => EntryCatalog.Read(new MemoryStream([.. bytes, 0])), "trailing catalog byte");
        var catalog = EntryCatalog.Read(new MemoryStream(bytes));
        bytes[^1] ^= 1;
        Reject(() => EntryCatalog.Read(new MemoryStream(bytes)), "changed segment");
        if (!catalog.Load(Entry).Write().SequenceEqual(package.Write()))
            throw new Exception("Catalog retained caller storage.");
        using var destination = new MemoryStream();
        Reject(() => EntryCatalog.Write([package, package], destination), "repeated catalog definition");
        Reject(() => EntryCatalog.Write([package, null!], destination), "missing catalog component");
        if (destination.Length != 0) throw new Exception("Published a rejected prefix.");
    }
}
