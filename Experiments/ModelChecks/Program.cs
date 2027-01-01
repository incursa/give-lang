// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

static void Independent()
{
    ProductDemandChecks.Run();
    ReaderChecks.Run();
    PlanDocumentChecks.Run();
    CompilerModelChecks.Run();
    CompilerScaleChecks.Run();
    OwnershipChecks.Run();
    ProofChecks.Run();
}

if (args is ["--filter", "plan-document" or "compiler-model" or "compiler-scale"] or ["--verify-compiler", ..])
{
    AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", false);
    if (System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault)
        throw new Exception("Expected generated JSON metadata only.");
    if (args is ["--filter", "plan-document"]) PlanDocumentChecks.Run();
    else if (args is ["--filter", "compiler-model"]) CompilerModelChecks.Run();
    else if (args is ["--filter", "compiler-scale"]) CompilerScaleChecks.Run();
    else if (args is ["--verify-compiler", _] or ["--verify-compiler", _, "--exercise" or "--compare-samples" or "--compile-probes"])
    {
        try { CompilerModelChecks.CheckFile(args[1], args.Length == 3 ? args[2] : null); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            Environment.ExitCode = 1;
        }
    }
    else
    {
        Console.Error.WriteLine("Expected --verify-compiler FILE [--exercise | --compare-samples | --compile-probes].");
        Environment.ExitCode = 2;
    }
    return;
}

if (args is ["--filter", "independent"])
{
    Independent();
    return;
}

static void Require(bool ok, string claim)
{
    if (!ok) throw new Exception(claim);
}

static void Reject(Action action, string claim)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception($"Accepted {claim}");
}

static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
static Activity Touch(int id, string resource) =>
    new(id, Form.Apply, "host.Touch", "int", [1], [], [], Effect.Ordered, resource);

static string Wire(Plan plan)
{
    string json = PlanDocument.Write([new("Probe", plan)]);
    var copy = PlanDocument.Read(Encoding.UTF8.GetBytes(json));
    Require(PlanDocument.Write(copy) == json, "Plan round trip");
    return json;
}

if (args is ["--browser"])
{
    Console.WriteLine(Wire(Plan.Create([Arg(1), Touch(2, "disk-1")], 2)));
    return;
}

// Generic structure checks visibility and reconstructs the last ordered occurrence per group.
var join = Plan.Create([Arg(1), Touch(2, "io") with { Groups = ["a"] },
    Touch(3, "io") with { Groups = ["b"] }, Touch(4, "io") with { Groups = ["a", "b"] }], 1);
Require(join.Roots is [1, 4] && join.Steps[3].Predecessors is [2, 3], "Grouped join");
Require(join.ReachableSlots() is [1, 2, 3, 4], "Both grouped predecessors of a completion root");
// Slots 2 and 3 are reachable exclusively through guard and After links.
// The first touch remains reachable via Previous. Slot 7 has no consumer.
var ordered = Plan.Create([Arg(1), Arg(2), Arg(3), Arg(4),
    Touch(5, "disk") with { Guards = [-2], After = [3] },
    Touch(6, "disk"), new(7, Form.Apply, "Div", "int", [1, 4], [], [])], 1);
Require(ordered.Roots is [1, 6] && ordered.ReachableSlots() is [1, 2, 3, 5, 6], "Order and permission closure");
var changed = JsonNode.Parse(Wire(join))!;
changed["exports"]![0]!["plan"]!["steps"]![3]!["predecessors"]!.AsArray().RemoveAt(0);
Reject(() => PlanDocument.Read(Encoding.UTF8.GetBytes(changed.ToJsonString())), "missing predecessor");
var unaryAdd = Plan.Create([Arg(1), new(2, Form.Apply, "Add", "int", [1], [], [])], 2);
Wire(unaryAdd);
Reject(() => MapPlan.Create(unaryAdd), "unary Add in map");

// A guard suppresses even an After demand. A selected failure still propagates.
Activity zero = new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0);
Activity div = new(3, Form.Apply, "Div", "int", [1, 2], [-1], []);
Activity copy = new(4, Form.Apply, "Copy", "int", [1], [], [3]);
var forced = MapPlan.Create(Plan.Create([Arg(1), zero, div, copy], 4));
Require(MapRunner.Run(forced, [1], 1) is [1], "Skipped predecessor");
Reject(() => MapRunner.Run(forced, [0], 1), "failed predecessor");
Reject(() => Plan.Create([Arg(1), zero, div, copy with { Inputs = [3] }], 4), "guard escape");
var select = MapPlan.Create(Plan.Create([Arg(1), zero, div with { Guards = [] },
    new(4, Form.Select, "Select", "int", [1, 1, 3], [], [])], 4));
Require(select.Item.ReachableSlots() is [1, 2, 3, 4], "Conditional faults remain possible");
Require(MapRunner.Run(select, [2, 1], 2) is [2, 1], "Unused division or result order");
Reject(() => MapRunner.Run(select, [0], 1), "selected division by zero");
foreach (var seed in new[] { select, forced })
{
    var chain = Enumerable.Range(5, 4093).Select(i => copy with { Id = i, Inputs = [i - 1], After = [] });
    var deep = MapPlan.Create(Plan.Create([.. seed.Item.Steps.Select(s => s.Activity), .. chain], 4097));
    Require(MapRunner.Run(deep, [2, 1], 2) is [2, 1], "Deep conditional demand");
    Reject(() => MapRunner.Run(deep, [0], 1), "Deep demanded failure");
}
var read = MapPlan.Unary("host.Size", "int", "int", Effect.Read);
int calls = 0;
var provider = new MapBinding<int, int>("host.Size", "int", "int", n => { calls++; return n; });
Reject(() => MapRunner.Run(read, [1], provider, 1), "wrong effect");
Require(calls == 0, "Provider invoked before validation");

// Stream recognition checks the entire protocol, including conditional work.
Activity[] body = [
    Arg(1) with { Type = "bytes" },
    new(2, Form.Apply, "host.Key", "bytes", [1], [], []),
    new(3, Form.Apply, "host.Decide", "int", [2], [], [], Effect.Ordered, "index"),
    new(4, Form.Constant, "Const", "int", [], [3], [], Literal: 1),
    new(5, Form.Constant, "Const", "int", [], [-3], [], Literal: 0),
    new(6, Form.Select, "Select", "int", [3, 4, 5], [], []),
    new(7, Form.Apply, "host.Transform", "bytes", [1], [6], []),
    new(8, Form.Select, "Select", "bytes", [6, 7, 2], [], []),
    new(9, Form.Apply, "host.Commit", "int", [6, 8], [], [], Effect.Ordered, "sink")
];
var stream = StreamPlan.Create(Plan.Create([.. body], 9));
Require(stream.Body.Roots is [9, 3] && stream.Transform == 7 && !stream.Invert, "Stream roles");
body[6] = body[6] with { Guards = [] };
var hoisted = Plan.Create([.. body], 9);
Reject(() => StreamPlan.Create(hoisted), "unconditional stream transform");

// Explicit host composition over a stable snapshot. Check streaming and indexed paths.
var range = RangePlan.Read(Encoding.UTF8.GetBytes(new RangePlan("host.Reset", "host.Cut", 2).Write()));
var binding = new RangeBinding(range.Reset, range.Cut, 2,
    (s, _) => Math.Min(3, s.Length), (s, _) => Math.Min(2, s.Length));
ByteSlice[] expected = [new(0, 2), new(2, 1), new(3, 2), new(5, 1), new(6, 1)];
foreach (int budget in new[] { 0, 16, 64 })
foreach (int workers in new[] { 1, 2 })
{
    var slices = RangeRunner.Run(range, binding, new byte[7], new(workers, budget)).ToArray();
    Require(slices.SequenceEqual(expected), "Range boundaries");
    int[] lengths = [.. slices.Select(s => s.Length)];
    Require(MapRunner.Run(select, lengths, workers).SequenceEqual(lengths), "Range to map order");
}
var broken = binding with { NextRecord = (s, _) => s.Length == 3 ? 2 : 0 };
foreach (int budget in new[] { 0, 16 })
    Reject(() => RangeRunner.Run(range, broken, new byte[3], new(1, budget)).ToArray(), "zero length");

// A dense but legal rule pair previously exceeded the reader's byte cap when indented.
static Plan DenseRule(int arity, int size = 256)
{
    List<Activity> steps = [];
    for (int id = 1; id <= arity; id++) steps.Add(Arg(id));
    for (int id = arity + 1; id <= size; id++)
        steps.Add(new(id, Form.Constant, "Const", "int", [], [.. Enumerable.Range(1, id - 1)], [], Literal: 1));
    return Plan.Create([.. steps], 1);
}
var search = new PrefixSearchPlan(DenseRule(3), DenseRule(4));
var partial = Plan.Create([Arg(1), Arg(2), Arg(3), div with { Id = 4, Guards = [] }], 1);
Require(partial.ReachableSlots() is [1], "Unreachable division");
Reject(() => new PrefixSearchPlan(partial, search.Decide), "dormant division in search");
string document = search.Write();
byte[] bytes = Encoding.UTF8.GetBytes(document);
Require(PrefixSearchPlan.Read(bytes).Write() == document, "Dense search round trip");
var dense = new PrefixSearchPlan(DenseRule(3, 560), DenseRule(4, 560)).Write();
Require(Encoding.UTF8.GetByteCount(dense) > 1 << 20 &&
    PrefixSearchPlan.Read(Encoding.UTF8.GetBytes(dense)).Write() == dense, "Wide search round trip");
Console.WriteLine($"PASS Plan, Map, Stream, Range, PrefixSearch ({bytes.Length} bytes)");
TextChecks.Run();
ByteChecks.Run();
LineChecks.Run();
Independent();
