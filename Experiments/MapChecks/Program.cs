// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static class Program
{
    private static int rejected;
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { rejected++; return; }
        throw new InvalidOperationException($"Accepted invalid {label}");
    }

    private static void Main(string[] args)
    {
        using var budget = CpuExecution.Limit(2);
        if (args is [var keep, var digest])
        {
            Group(MapPlan.Read(File.ReadAllBytes(keep)), MapPlan.Read(File.ReadAllBytes(digest)));
            return;
        }

        if (args.Length != 0) throw new ArgumentException("Expected KEEP.json DIGEST.json or no arguments.");
        RangeChecks.Test();
        Arithmetic();
        Providers();
        HostileWire();
        Console.WriteLine($"PASS item graph, ordered results, binding preflight, cancellation, {rejected} rejections");
    }

    private static readonly Activity Parameter = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);

    private static MapPlan RoundTrip(Plan item)
    {
        var map = MapPlan.Create(item);
        var wire = map.Write();
        var copy = MapPlan.Read(Encoding.UTF8.GetBytes(wire));
        Require(copy.Write() == wire, "Map did not round trip");
        return copy;
    }

    private static void Arithmetic()
    {
        // An eager Div would fail at zero. The selected negative arm truncates toward zero.
        var conditional = RoundTrip(Plan.Create([
            Parameter,
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 17),
            new(3, Form.Apply, "Div", "int", [2, 1], [1], []),
            new(4, Form.Apply, "Mul", "int", [2, 2], [-1], []),
            new(5, Form.Select, "Select", "int", [1, 3, 4], [], []),
            new(6, Form.Apply, "Add", "int", [5, 5], [], [3, 4])
        ], 6));
        var inputs = Enumerable.Range(-250, 501).ToArray();
        foreach (int workers in new[] { 1, 2 })
            Require(MapRunner.Run(conditional, inputs, workers).SequenceEqual(
                inputs.Select(x => 2 * (x == 0 ? 289 : 17 / x))), "Wrong arithmetic");

        // Same unused faulting operation becomes necessary with an explicit After.
        var unused = new Activity(2, Form.Apply, "Mod", "int", [1, 1], [], []);
        var copy = new Activity(3, Form.Apply, "Copy", "int", [1], [], []);
        Require(MapRunner.Run(RoundTrip(Plan.Create([Parameter, unused, copy], 3)), [0], 2) is [0], "Eager fault");
        var serial = RoundTrip(Plan.Create([Parameter, unused, copy with { After = [2] }], 3));
        Reject(() => MapRunner.Run(serial, [0], 2), "lost After failure");

        var wrap = RoundTrip(Plan.Create([Parameter,
            new(2, Form.Apply, "Add", "int", [1, 1], [], [])], 2));
        Require(MapRunner.Run(wrap, [int.MaxValue], 2) is [-2], "Wrong integer wrap");
        var chain = new[] { Parameter }.Concat(Enumerable.Range(2, 255).Select(i =>
            new Activity(i, Form.Apply, "Copy", "int", [i - 1], [], [])));
        var longest = RoundTrip(Plan.Create([.. chain], 256));
        Require(MapRunner.Run(longest, [-1, 0, 1], 2) is [-1, 0, 1], "Lost maximum-depth result");
        var invalid = new Activity(2, Form.Apply, "Mystery", "int", [1], [], []);
        Reject(() => MapPlan.Create(Plan.Create([Parameter, invalid], 1)), "dead unknown operation");
        Reject(() => MapPlan.Create(Plan.Create([Parameter, invalid with { Name = "Add" }], 2)), "arity");
        Reject(() => MapPlan.Create(Plan.Create([Parameter, Parameter with { Id = 2, Literal = 1 }], 1)), "second input");
        Reject(() => MapPlan.Create(Plan.Create([Parameter, invalid with
            { Name = "host.Commit", Effect = Effect.Ordered, Resource = "sink" }], 2)), "ordered item");
        Reject(() => MapPlan.Create(Plan.Create([Parameter, unused with { Effect = Effect.Read }], 1)), "hidden read");
    }

    private static void Providers()
    {
        var plan = MapPlan.Unary("host.Value", "int", "int", Effect.Read);
        int calls = 0;
        var binding = new MapBinding<int, int>("host.Value", "int", "int",
            x => { Interlocked.Increment(ref calls); return x; }, Effect.Read);
        foreach (var bad in new[] { binding with { Effect = Effect.Pure }, binding with { Name = "host.value" },
            binding with { Input = "text" }, binding with { Output = "bytes" }, binding with { Apply = null! } })
            Reject(() => MapRunner.Run(plan, [1], bad, 2), "binding");
        Reject(() => MapRunner.Run(plan, [], binding with { Effect = Effect.Ordered }, 2), "empty binding");
        Reject(() => MapRunner.Run(plan, [1], 2), "unbound capability");
        Reject(() => MapRunner.Run(plan, ["1"], new MapBinding<string, int>(
            "host.Value", "int", "int", _ => 1, Effect.Read), 2), "wrong CLR input");
        Reject(() => MapRunner.Run(plan, [1], new MapBinding<int, string>(
            "host.Value", "int", "int", _ => "1", Effect.Read), 2), "wrong CLR output");
        var asyncPlan = MapPlan.Unary("host.Fetch", "int", "Result", Effect.Read);
        Reject(() => MapRunner.Run(asyncPlan, [1], new MapBinding<int, Task<int>>(
            "host.Fetch", "int", "Result", Task.FromResult, Effect.Read), 2), "asynchronous delegate");
        Reject(() => MapRunner.Run(plan, [1], binding with { Name = "host.Other" }, 2), "named read alias");
        using var source = new CancellationTokenSource();
        source.Cancel();
        try { MapRunner.Run(plan, [1], binding, 2, source.Token); throw new Exception("Missed cancellation"); }
        catch (OperationCanceledException error) when (error.CancellationToken == source.Token) { }
        Require(calls == 0, "Provider ran before preflight");

        using var last = new ManualResetEventSlim();
        var delayed = binding with { Apply = x =>
        {
            if (x == 0) Require(last.Wait(TimeSpan.FromSeconds(10)), "Blocked independent input");
            if (x == 2) last.Set();
            return x;
        }};
        Require(MapRunner.Run(plan, [0, 1, 2], delayed, 2) is [0, 1, 2], "Results followed completion order");
    }

    private static void HostileWire()
    {
        Reject(() => MapPlan.Unary("Copy", "int", "int"), "unqualified capability");
        Reject(() => MapPlan.Unary("host.Invalid", "bad type", "int"), "invalid type label");
        var json = MapPlan.Unary("host.Value", "int", "int").Write();
        void Invalid(string text) => Reject(() => MapPlan.Read(Encoding.UTF8.GetBytes(text)), "wire");
        Invalid("null");
        Invalid(json.Insert(1, "\"schema\":\"monad.map.v1\","));
        Invalid(json.Insert(1, "\"workers\":0,"));
        Invalid(json.Replace("monad.map.v1", "monad.map.v9"));
        Invalid(json.Replace("host.Value", "host.\\ud800"));
        Invalid(json.Replace("\"effect\":\"pure\"", "\"effect\":\"read\",\"effect\":\"pure\""));
        Reject(() => MapPlan.Read([0xff]), "invalid UTF-8");
        Reject(() => MapPlan.Read(new byte[1_048_577]), "oversized document");

        foreach (var change in new Action<JsonNode, JsonNode, JsonNode>[]
        {
            (d, _, _) => d["order"] = "completion",
            (d, _, _) => d["input"] = "bytes",
            (d, _, _) => d["output"] = "lines",
            (d, _, _) => d["item"] = null,
            (d, _, _) => d["item"]!["exports"]![0]!["name"] = "Other",
            (_, p, _) => p["roots"]![0] = 1,
            (_, p, _) => p["steps"]![1]!["previous"] = 1,
            (_, p, _) => p["steps"]![0] = null,
            (_, _, a) => a["inputs"]![0] = 2,
            (_, _, a) => a["name"] = "host..Value",
            (_, _, a) => a["effect"] = "PURE",
            (_, _, a) => a["effect"] = 0,
            (_, _, a) => a.AsObject().Remove("effect"),
            (_, _, a) => a["resource"] = "terminal",
            (_, _, a) => a["groups"] = new JsonArray("private"),
            (_, _, a) => a["after"] = new JsonArray(1)
        })
        {
            var doc = JsonNode.Parse(json)!;
            var item = doc["item"]!["exports"]![0]!["plan"]!;
            change(doc, item, item["steps"]![1]!["activity"]!);
            Invalid(doc.ToJsonString());
        }
    }

    // Generated data only. Stable memory-backed reads model independent file snapshots.
    private sealed record Candidate(string Value);

    private static void Group(MapPlan keep, MapPlan digest)
    {
        Candidate[] data = [new("red"), new("blue"), new("red"), new("green"), new("green")];
        var hashes = MapRunner.Run(digest, data, new MapBinding<Candidate, byte[]>(
            "Fclones.Digest", "Candidate", "bytes", c => SHA256.HashData(Encoding.UTF8.GetBytes(c.Value)),
            Effect.Read), 2);
        var partitions = Enumerable.Range(0, data.Length).GroupBy(i => Convert.ToHexString(hashes[i])).ToArray();
        int[] counts = partitions.Select(g => g.Count()).ToArray();
        int[] flags = keep.Operation == null
            ? MapRunner.Run(keep, counts, 2)
            : MapRunner.Run(keep, counts,
                new MapBinding<int, int>("Fclones.Rules.Keep", "int", "int", n => n > 1 ? 1 : 0), 2);
        Console.WriteLine(JsonSerializer.Serialize(partitions.Where((_, i) => flags[i] != 0).Select(g => g.ToArray())));
    }
}
