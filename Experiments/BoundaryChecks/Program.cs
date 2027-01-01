// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

static void Check(bool ok, string claim)
{
    if (!ok) throw new Exception(claim);
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Unexpected acceptance");
}

static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
static Activity Const(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
static Activity Op(int id, string name, params int[] inputs) =>
    new(id, Form.Apply, name, "int", [.. inputs], [], []);
static Activity Ordered(int id, string name, int input) =>
    Op(id, name, input) with { Effect = Effect.Ordered, Resource = "store", Groups = ["counter"] };

var twice = new NamedPlan("Math.Twice", Plan.Create([Arg(1), Op(2, "Add", 1, 1)], 2));
var first = new NamedPlan("Math.First", Plan.Create([Arg(1), Arg(2), Op(3, "call.Math.Twice", 1)], 3));
var math = new EntryRegistry([first, twice]);
Check(math.Analyze("Math.First").RequiredArguments is [0], "Library analysis needs no application");
Check(math.Link(["Math.First"], []).Single().Value.Bindings.Count == 0, "Closed math");

// An open pure provider can be declared before the application chooses a binding.
// Its signature must propagate across a helper call and match even on a dormant path.
var scale = new NamedPlan("Math.Scale", Plan.Create([Arg(1), Op(2, "host.Scale", 1)], 2));
var caller = new NamedPlan("Price.Scale", Plan.Create([Arg(1), Op(2, "call.Math.Scale", 1)], 2));
var open = new EntryRegistry([scale, caller, twice]);
Check(open.Analyze("Price.Scale").Requirements is [{ Name: "host.Scale", Effect: Effect.Pure }], "Lost import");
Reject(() => open.Link(["Price.Scale"], []));
Reject(() => open.Link(["Price.Scale"], [new(new("host.Scale", ["int"], "int", Effect.Read))]));
Check(open.Link(["Math.Twice"], []).Count == 1, "Unlinked sibling poisoned math");
Check(open.Link(["Price.Scale"], [new(new("host.Scale", ["int"], "int", Effect.Pure))])
    ["Price.Scale"].Bindings.Count == 1, "Resolved pure import");

var definitions = new List<NamedPlan> { first, twice };
var count = new HostBinding(new("host.Count", ["int"], "int", Effect.Ordered, "store", ["counter"]), "service");
var providers = new List<HostBinding> { count };
string[] entries = new string[100];
for (int i = 0; i < entries.Length; i++)
{
    string local = $"Private.Route{i}", deferred = $"host.Lookup{i}";
    entries[i] = $"Api.Route{i}";
    definitions.Add(new(local, Plan.Create([Arg(1), Const(2, i), Op(3, "Add", 1, 2)], 3)));
    definitions.Add(new(entries[i], Plan.Create([
        Arg(1), Op(2, deferred, 1) with { Effect = Effect.Read }, Op(3, "call." + local, 1),
        Op(4, "call.Math.First", 3, 2), Ordered(5, "host.Count", 4)
    ], 4)));
    providers.Add(new(new(deferred, ["int"], "int", Effect.Read)));
}
var registry = new EntryRegistry([.. definitions]);
var app = registry.Link([.. entries], [.. providers]);
Check(app.Count == 100, "Entry count");
for (int i = 0; i < entries.Length; i++)
{
    var route = app[entries[i]];
    var dependencies = route.Entry.Dependencies;
    Check(dependencies.Length == 3 && dependencies.Any(d => d.Name == $"Private.Route{i}") &&
        dependencies.Any(d => ReferenceEquals(d, registry.Analyze("Math.First"))) &&
        dependencies.Any(d => ReferenceEquals(d, registry.Analyze("Math.Twice"))), "Wrong dependency closure");
    Check(route.Entry.Slots is [1, 3, 4, 5] && route.Entry.Plan.Roots is [4, 5], "Demand or completion leak");
    Check(route.Bindings.Count == 2 && route.Bindings.ContainsKey($"host.Lookup{i}") &&
        ReferenceEquals(route.Bindings["host.Count"], count), "Host authority leaked between routes");
}
Check(registry.Link([entries[0]], [count, providers[1]]).Count == 1, "Unrelated root required");
Reject(() => registry.Link([entries[0]], [count])); // Even the undemanded read needs a valid declaration.
Reject(() => registry.Link([entries[0]], [count, providers[2]]));

// Test-only host for this straight-line subset. Each call allocates fresh cells.
// The one event loop and receiver outlive the cells, including failed invocations.
int counter = 0;
int Invoke(LinkedEntry route, int input)
{
    int Call(EntrySummary fn, Func<int>[] arguments)
    {
        var memo = new Dictionary<int, int>();
        int Get(int id)
        {
            if (memo.TryGetValue(id, out int result)) return result;
            var a = fn.Plan.Steps[id - 1].Activity;
            result = a.Name switch
            {
                "Parameter" => arguments[id - 1](),
                "Const" => a.Literal!.Value,
                "Add" => checked(Get(a.Inputs[0]) + Get(a.Inputs[1])),
                "host.Count" when ReferenceEquals(route.Bindings[a.Name], count) =>
                    checked(counter += Get(a.Inputs[0])),
                _ when a.Name.StartsWith("call.", StringComparison.Ordinal) =>
                    Call(fn.Dependencies.Single(d => d.Name == a.Name[5..]),
                        [.. a.Inputs.Select(n => (Func<int>)(() => Get(n)))]),
                _ => throw new Exception($"Unexpected demand {a.Name}")
            };
            return memo[id] = result;
        }
        foreach (int root in fn.Plan.Roots) Get(root);
        return Get(fn.Plan.Result);
    }
    return Call(route.Entry, [() => input]);
}

var events = new Queue<(int Route, int Input)>();
events.Enqueue((0, int.MaxValue));
for (int i = 99; i >= 0; i--) events.Enqueue((i, i + 1));
events.Enqueue((0, 7));
int succeeded = 0, failed = 0;
while (events.TryDequeue(out var request))
{
    try
    {
        int answer = Invoke(app[entries[request.Route]], request.Input);
        Check(answer == 2 * (request.Input + request.Route), "Request state leaked");
        succeeded++;
    }
    catch (OverflowException) when (request.Input == int.MaxValue) { failed++; }
}
Check(succeeded == 101 && failed == 1 && counter == 20014, "Shared receiver or failure isolation");

// Ordered predecessor, guard and serial dependencies survive without a path to the return value.
var guarded = Plan.Create([
    Arg(1), Const(2, 99), Op(3, "Copy", 2), Ordered(4, "host.Count", 2),
    Ordered(5, "host.Count", 2) with { Guards = [-1], After = [3] }
], 2);
var chain = Plan.Create([
    Arg(1), Ordered(2, "host.Update", 1) with { Groups = default },
    Ordered(3, "host.Update", 1) with { Groups = default }
], 1);
var boundary = new EntryRegistry([new("Api.Guarded", guarded), new("Api.Local", chain)]);
Check(boundary.Analyze("Api.Local").Slots is [1, 2, 3], "Missing invocation-local Previous");
Reject(() => boundary.Link(["Api.Guarded", "Api.Local"],
    [count, new(new("host.Update", ["int"], "int", Effect.Ordered, "store"), "service")]));
Check(boundary.Analyze("Api.Guarded").Slots is [1, 2, 3, 4, 5], "Missing guard, After or predecessor");
foreach (var wrong in new HostRequirement[]
{
    count.Contract with { Inputs = ["text"] }, count.Contract with { Output = "long" },
    count.Contract with { Groups = ["other"] }, count.Contract with { Resource = "other" },
    count.Contract with { Groups = default }
})
    Reject(() => boundary.Link(["Api.Guarded"], [new(wrong, "service")]));
Reject(() => boundary.Link(["Api.Guarded"], [count with { Scope = null }]));
Reject(() => boundary.Link(["Api.Guarded"], [new(new("host.Count", ["int"], "int", Effect.Pure))]));
Reject(() => boundary.Link(["Api.Guarded"], [count, count]));
var sibling = count.Contract with { Name = "host.Other" };
Reject(() => boundary.Link(["Api.Guarded"], [count, new(sibling, "another")]));
Reject(() => boundary.Link(["Api.Guarded"], [count, new(sibling with { Resource = "other" }, "service")]));
Reject(() => boundary.Link(["Api.Guarded"], [count, new(sibling with { Groups = default }, "service")]));
Reject(() => new EntryRegistry([first]));
Reject(() => new EntryRegistry([twice, twice]));
Reject(() => new EntryRegistry([twice with { Name = "Twice" }]));
Reject(() => new EntryRegistry([new("Api.Cycle", Plan.Create([Op(1, "call.Api.Cycle")], 1))]));
Reject(() => new EntryRegistry([twice, new("Api.Bad", Plan.Create([Op(1, "call.Math.Twice")], 1))]));
Reject(() => new EntryRegistry([new("Api.Unbound", Plan.Create([Arg(1), Op(2, "Unknown", 1)], 1))]));
Reject(() => new EntryRegistry([new("Api.Guarded", guarded),
    new("Api.Mask", Plan.Create([Arg(1), Op(2, "call.Api.Guarded", 1)], 2))]));
Console.WriteLine($"PASS {app.Count} entries, {definitions.Count} definitions, {succeeded} successes, {failed} expected overflow, counter {counter}");
