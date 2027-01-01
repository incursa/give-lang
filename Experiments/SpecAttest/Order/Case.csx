// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad;
using Monad.Compiler;

const string Root = "main/receipt/";
const string Modifier = "serial int ProcessOrder(";
string[] actions = ["validation/paid", "shipment/sent", "notice/email"];
string[] resources = ["payment", "shipping", "confirmation"];
bool v0 = args[0] == "--v0-json";
bool typed = !v0 && args[0] != "--json";
string mode = typed ? "typed" : v0 ? "v0-block" : "json";
string input = typed ? args[0] : args[1];
var template = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
if (v0)
{
    // Identity only for this positive constant. v0 does not expose copy as a source operation.
    foreach (var step in template["functions"]!.AsArray().SelectMany(f => f!["body"]!.AsArray()))
        if (step!["op"]!.GetValue<string>() == "copy") step["op"] = "check";
}
var process = template["functions"]![1]!.AsObject();
process.Remove("serial");
var ordinary = Frontend.Parse(template.ToJsonString());
Source? marked = null, block = null;
if (typed)
{
    string text = File.ReadAllText(input);
    marked = Emit(text);
    string unmarked = Change(text, Modifier, "int ProcessOrder(");
    ordinary = Emit(unmarked);
    string wrapped = Change(unmarked, "var validation", "serial steps { var validation");
    block = Emit(Change(wrapped, "return notice;", "} return notice;"));
    Reject(Change(text, "ProcessOrder(order)", "ProcessOrder(raw)"), "MS3040");
    Reject("type CustomerId(int);\n" + Change(text, "OrderId(raw)", "CustomerId(raw)"), "MS3040");
}
else if (!v0)
{
    process["serial"] = true;
    marked = Frontend.Parse(template.ToJsonString());
}

var wrapper = ordinary.Functions.Single(f => f.Name == "ProcessOrder");
block ??= new Source(ordinary.Functions.Select(f => f == wrapper
    ? f with { Body = [new Step("steps", "serial", Body: f.Body)] } : f).ToArray());
var parallelRuns = Explore(ordinary, "", false);
var serialRuns = Explore(block, "steps/", true);
if (marked != null)
    Require(Explore(marked, "", true).SetEquals(serialRuns), "serial function and block schedules differ");
CheckBoundaries();
Console.Error.WriteLine($"PASS {mode}: 8 fault sets, default {parallelRuns.Count}, serial block {serialRuns.Count}" +
    (marked is null ? "" : $", serial function {serialRuns.Count}") + " schedules. Boundary controls passed.");
WriteEvidence();

HashSet<string> Explore(Source source, string path, bool serial)
{
    var graph = Validation.Compile(source);
    var ids = actions.Select(a => Root + path + a).ToArray();
    Require(graph.Nodes.Where(n => n.Resource != null).Select(n => n.Id).SequenceEqual(ids), "effect identities");
    var orders = new HashSet<string>(StringComparer.Ordinal);
    for (int mask = 0; mask < 8; ++mask)
    {
        bool Fails(int i) => (mask & (1 << i)) != 0;
        var faults = ids.Where((_, i) => Fails(i)).ToArray();
        // Hand oracle. The first failed serial sibling cuts off subsequent attempts.
        int attempts = !serial ? 3 : Fails(0) ? 1 : Fails(1) ? 2 : 3;
        var attempted = Enumerable.Range(0, attempts).ToArray();
        var expected = new Observation(
            attempts == 3 && !Fails(2) ? new() { ["result"] = 42 } : [],
            attempted.OrderBy(i => resources[i], StringComparer.Ordinal).Select(i =>
                new Event(ids[i], resources[i], "write", Fails(i) ? null : 42, Fails(i) ? "injected" : null)).ToArray(),
            attempted.Where(Fails).Select(i => new Failure(ids[i], "injected")).OrderBy(f => f.Id, StringComparer.Ordinal).ToArray(),
            attempted.Where(i => !Fails(i)).ToDictionary(i => resources[i], _ => 42));
        Require(Compare.Equal(expected, Reference.Evaluate(source, faults)), $"source oracle {mask}");
        var runs = Simulator.Explore(graph, faults, 100);
        // 6! / (2!)^3 interleavings or a serial prefix followed by freely settling blocked nodes.
        int count = !serial ? 90 : attempts == 1 ? 24 : attempts == 2 ? 2 : 1;
        Require(runs.Complete && runs.Runs.Length == count, $"schedule count {mask}");
        bool early = false;
        foreach (var run in runs.Runs)
        {
            Require(Compare.Equal(expected, run.Observation), $"graph oracle {mask}");
            var trace = run.Trace;
            int Position(int i) => Array.FindIndex(trace, f => f.Id == ids[i]);
            for (int i = 0; i < 3; ++i)
            {
                string state = i >= attempts ? "blocked" : Fails(i) ? "failed" : "ok";
                Require(trace[Position(i)].State == state, $"disposition {ids[i]}");
                int first = Array.FindIndex(trace, f => f.Id == ids[i][..ids[i].LastIndexOf('/')] + "/id");
                Require(first >= 0 && trace[first].State == (i >= attempts ? "blocked" : "ok"), "helper entry");
                if (serial && i > 0 && i < attempts)
                    Require(Position(i - 1) < first, "serial helper order");
            }
            early |= Position(2) < Position(0);
            string order = string.Join(",", trace.Select(f => f.Id.Replace(Root + path, Root, StringComparison.Ordinal)));
            Require(orders.Add($"{mask}/{order}"), "duplicate schedule");
        }
        Require(early == !serial, "confirmation before payment");
    }
    return orders;
}

void CheckBoundaries()
{
    // A value can leave a helper before a later failing child, even with a serial helper body.
    var helper = new Function("Early", [], [new("v", "const", Value: 42), new("late", "read", Resource: "db")],
        new() { ["result"] = "v" });
    var caller = new Function("main", [], [new("h", "call", Function: "Early", Args: []),
        new("use", "write", ["h.result"], Resource: "audit")], new() { ["result"] = "use" });
    var source = new Source([caller, helper]);
    if (!v0)
    {
        var json = JsonNode.Parse(Format.Json(source))!;
        json["functions"]![1]!["serial"] = true;
        source = Frontend.Parse(json.ToJsonString());
    }
    var early = Simulator.Explore(Validation.Compile(source), ["main/h/late"], 10);
    Require(early.Complete && early.Runs.Any(r => r.Trace[1].Id == "main/use") &&
        early.Runs.All(r => r.Observation.Values["result"] == 42 && r.Observation.World["audit"] == 42 &&
            r.Observation.Failures.Single().Id == "main/h/late"), "whole-call barrier");

    // Failed writes settle, and same-resource reads wait for settlement without inheriting failure.
    var read = Emit("fn main() { let v = 42; let w = write(db, v); let r = read(db); return { result = r }; }");
    var settled = Simulator.Explore(Validation.Compile(read), ["main/w"], 10);
    Require(settled.Complete && settled.Runs.Length == 1 && settled.Runs[0].Observation is
        { Effects: [{ Id: "main/w", Error: "injected" }, { Id: "main/r", Value: 0 }], World.Count: 0 }, "order vs success");
    Reject("fn main() { let x = call UnknownProvider(); return { result = x.result }; }", "MS3010");
}

static EmitResult Compile(string text) => new Compilation(SyntaxTree.ParseText(text)).Emit();

static Source Emit(string text)
{
    var result = Compile(text);
    return result.Source ?? throw new InvalidDataException(string.Join(", ", result.Diagnostics));
}

static void Reject(string text, string code)
{
    var result = Compile(text);
    Require(result.Source == null && result.Graph == null && result.Diagnostics.Any(d => d.Code == code),
        $"expected binding rejection {code}");
}

static string Change(string text, string before, string after)
{
    Require(text.Split(before, StringSplitOptions.None).Length == 2, $"expected one '{before}'");
    return text.Replace(before, after, StringComparison.Ordinal);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

void WriteEvidence()
{
    static string Hash(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    string digest = Hash(input);
    string cli = Hash(typeof(Validation).Assembly.Location);
    string simulation = Hash(typeof(Simulator).Assembly.Location);
    string compiler = Hash(typeof(Compilation).Assembly.Location);
    string version = Hash(typeof(Program).Assembly.Location);
    var now = DateTimeOffset.UtcNow;
    object Entry(int rule, string summary, params int[] checks) => new
    {
        requirement_id = $"REQ-MSH-ORDER-{rule:D4}",
        observations = new[] { new {
            kind = "test", status = "passed", summary,
            refs = checks.Select(id => $"VER-MSH-ORDER-{id:D4}").Concat(
                [$"source-sha256:{digest}", $"cli-sha256:{cli}", $"simulation-sha256:{simulation}", $"compiler-sha256:{compiler}"]).ToArray()
        } }
    };
    List<object> requirements = [
        Entry(1, $"{mode}: 90 default schedules per fault set, including confirmation before payment.", 1, 2),
        Entry(2, marked is null ? "Serial block only, 102 schedules." : "Serial function and block agree across 102 schedules each.", 1, 2),
        Entry(3, v0 ? "Ordinary helper result survived late failure." : "Serial helper result survived late failure.", 3),
        Entry(4, "A same-resource read returned zero after a failed write.", 3),
        Entry(5, "All seven nonempty fault subsets matched independent attempt and failure oracles.", 2),
        Entry(6, "Unresolved v0 call rejected during binding.", 3)
    ];
    if (typed) requirements.Add(Entry(7, "OrderId accepted, raw int and CustomerId rejected.", 3));
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        snapshot_id = $"order-{mode}-{now.UtcTicks}", generated_at = now,
        producer = new { name = "Order conformance experiment", version }, requirements
    }, new JsonSerializerOptions { WriteIndented = true }));
}
