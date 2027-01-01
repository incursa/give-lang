// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using FrozenContracts;
using FrozenEffects;
using Monad.Computation;
using Monad.MapExecution;
using static FrozenEffects.Mark;
using static FrozenContracts.Analysis;

const string audit = "host.Ledger.Append", fetch = "host.Ledger.Fetch", validate = "host.Verify", spare = "host.Spare";
ImmutableArray<string> catalog = [audit, fetch, validate, spare];
int checks = 0;
void Expect(bool condition, string why)
{
    if (!condition) throw new Exception(why);
    checks++;
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

ImmutableDictionary<string, Signature> Analyze(params Routine[] methods) => Signature.Analyze(catalog, methods);
void Invalid(params Routine[] methods) => Reject<InvalidDataException>(() => Analyze(methods));
Routine Api(string name, Bound signature, params Fact[] body) => new(name, Visibility.Public, signature, [.. body]);
Routine Helper(string name, int arity, params Fact[] body) =>
    new(name, Visibility.Private, new([.. Enumerable.Repeat(Infer, arity)]), [.. body]);

var get = Api("Get", new([Read]), new Use(0, UseKind.Read));
var push = Api("Push", new([Mut]), new Use(0, UseKind.Write));
var edit = Helper("Edit", 2, new Call("Push", [1]));
var make = Api("Make", new([Read]), new Call("Edit", [0, Local]));
var outside = Helper("Outside", 2, new Call("Edit", [0, 1]));
var same = Helper("Both", 1, new Call("Edit", [0, 0]));
var sig = Analyze(get, push, edit, make, outside, same);
Expect(sig["Get"].CanStage(Access.Frozen), "Empty public bound");
Expect(sig["Push"].Mutates == 1 && !sig["Push"].CanStage(Access.Frozen), "Receiver marker");
Expect(sig["Make"].Mutates == 0 && sig["Make"].LocalMutation && sig["Make"].CanStage(Access.Frozen),
    "Owned local should discharge mutation");
Expect(sig["Outside"].Mutates == 2 && sig["Both"].Mutates == 1, "Aliases lost a write");
Invalid(Api("Bad", new([Read]), new Use(0, UseKind.Write)));
Invalid(Api("Bad", new([Read, Read]), new Call("Edit", [0, 1])), edit, push);
Invalid(Api("Bad", new([Read]), new Validator("Push", [0])), push);
Invalid(Api("Bad", new([Frozen | Mut])));
Invalid(Api("Bad", new([Escape])));
Invalid(Api("Bad", new([Infer])));
Invalid(Api("Bad", new([Read]), new Observe(External.Network)));

var check = Helper("Check", 1, new Host(validate));
var read = Api("Read", new([Read], [fetch, validate]), new Validator("Check", [0]), new Host(fetch));
var caller = Helper("Caller", 1, new Call("Read", [0]));
var named = Analyze(check, read, caller)["Caller"];
Expect(named.Uses.SetEquals([fetch, validate]) && !named.CanStage(Access.Frozen), "Lost validator effects");
Invalid(check, read with { Signature = new([Read], [fetch]) });
Invalid(check, read with { Signature = new([Read], [audit, validate]) });
Invalid(Api("Bad", new([Read], ["host.Unknown"])));
Invalid(Api("Bad", new([Read], [fetch, fetch])));
Invalid(Helper("Bad", 1, new Host("host.unknown")));
var append = Helper("Append", 1, new Host(audit), new Use(0, UseKind.Write));
var withLocal = Helper("Log", 1, new Call("Append", [Local]));
var log = Analyze(withLocal, append)["Log"];
Expect(log.Mutates == 0 && log.LocalMutation && log.Uses.SetEquals([audit]) && !log.CanStage(Access.Frozen),
    "Local builder swallowed a host write");
Invalid(append, Api("Bad", new([Read]), new Call("Append", [Local])));

// Conservative names close over recursive calls and declared slack.
var loopA = Helper("A", 1, new Call("B", [0]), new Host(fetch));
var loopB = Helper("B", 1, new Call("A", [0]), new Host(validate));
foreach (var summary in Analyze(loopA, loopB).Values)
    Expect(summary.Uses.SetEquals([fetch, validate]), "Lost cyclic named use");
Invalid(Api("Outer", new([Read]), new Call("Inner", [0])), Api("Inner", new([Read], [audit])));

// A specialization binds a known callback body and a ceiling on what it can do.
var invoke = new Apply("Edit", [0], [1], new([Read, Mut]));
var map = Helper("Map", 2, invoke);
Expect(Analyze(map, edit, push)["Map"].Mutates == 2, "Callback formal substitution");
Invalid(Helper("Map", 2, invoke with { Limit = new([Read, Read]) }), edit, push);
var broadLimit = new Apply("Get", [], [0], new([Read], [audit]));
Expect(Analyze(Helper("Known", 1, broadLimit), get)["Known"].Uses.IsEmpty,
    "A generic ceiling introduced a use");
var localCall = invoke with { Arguments = [Local] };
Expect(Analyze(Helper("Map", 1, localCall), edit, push)["Map"].CanStage(Access.Frozen),
    "A confined callback should stage");
var capture = invoke with { Captures = [Local], Arguments = [0] };
Invalid(Helper("Map", 1, capture with { Retained = true }), edit, push);
var retained = Helper("Remember", 2, invoke with { Retained = true });
var remembered = Analyze(retained, edit, push)["Remember"];
Expect(remembered.Escapes == 1 && remembered.Mutates == 2, "Retention and parameter mutation conflated");
var keep = Api("Keep", new([Mut | Escape]), new Use(0, UseKind.Escape));
var keepApply = new Apply("Keep", [], [0], new([Mut]));
Invalid(keep, Helper("Use", 1, keepApply));
Invalid(keep, Api("Bad", new([Mut]), new Call("Keep", [0])));
Invalid(keep, Helper("Bad", 1, new Call("Keep", [Local])));
var callback = new Apply("Check", [], [0], new([Read], [validate]));
Expect(Analyze(Helper("Map", 1, callback), check)["Map"].Uses.SetEquals([validate]), "Callback use");
Invalid(check, Helper("Map", 1, callback with { Limit = new([Read], [fetch]) }));
Invalid(check, Api("Map", new([Read]), callback));
Invalid(Helper("Unknown", 1, callback with { Target = "Missing" }));
var imported = new Routine("Imported", Visibility.Import, new([Read], []), []);
Invalid(imported with { Signature = new([Read]) });
Invalid(imported, Helper("Map", 1, callback with { Target = "Imported" }));
Expect(!Analyze(imported, Helper("Use", 1, new Call("Imported", [0])))["Use"].CanStage(Access.Frozen),
    "External code cannot certify itself for staging");

// Real checked package. The validator is demanded before fetching. A host
// operation supplying a dropped argument still needs a binding but never runs.
static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
static Activity Op(int id, string name, params int[] args) =>
    new(id, Form.Apply, name, "int", [.. args], [], [], name.StartsWith("host.", StringComparison.Ordinal)
        ? Effect.Read : Effect.Pure);
var first = Plan.Create([Arg(1), Arg(2)], 1);
var route = Plan.Create([Arg(1), Op(2, validate, 1), Op(3, fetch), Op(4, spare),
    Op(5, "Require", 2, 3), Op(6, "call.App.First", 5, 4)], 6);
const string entry = "App.Fetch";
const string commit = "App.Commit";
var ordered = Plan.Create([Arg(1), Op(2, audit) with { Effect = Effect.Ordered, Resource = "ledger" }], 1);
var pkg = EntryPackage.Read(new EntryPackage(
    [new("App.First", first), new(entry, route), new(commit, ordered)], [entry, commit]).Write());
var declared = Api("Fetch", new([Read], catalog), new Validator("Check", [0]), new Host(fetch), new Host(spare));
var ceiling = Analyze(declared, check)["Fetch"];
ceiling.CheckRequirements(pkg, entry);
Reject<InvalidDataException>(() => named.CheckRequirements(pkg, entry));
Reject<InvalidDataException>(() => pkg.Link([entry], []));
HostBinding verify = new(new(validate, ["int"], "int", Effect.Read));
HostBinding load = new(new(fetch, [], "int", Effect.Read));
HostBinding unused = new(new(spare, [], "int", Effect.Read));
HostBinding extra = new(new(audit, [], "int", Effect.Ordered, "ledger"), "journal");
Reject<InvalidDataException>(() => pkg.Link([entry], [verify, load]));
Reject<InvalidDataException>(() => pkg.Link([entry], [verify, load, new(new(spare, [], "int", Effect.Pure))]));
var linked = pkg.Link([entry], [verify, load, unused, extra])[entry];
Expect(!linked.Bindings.ContainsKey(audit) && ceiling.Uses.Contains(audit), "Upper bound granted excess authority");
Expect(!linked.Entry.Slots.Contains(4) && linked.Bindings.ContainsKey(spare), "Binding became demand");
var observed = new List<string>();
var runner = new EntryRunner(linked, (binding, values) =>
{
    observed.Add(binding.Contract.Name);
    return binding.Contract.Name switch { validate => values[0], fetch => 37, _ => throw new Exception("Unused host invoked") };
});
foreach (var run in new Func<object[], object>[] { a => runner.RunChecked(a), a => runner.Run(a) })
{
    observed.Clear();
    Expect(run([1]) is 37 && observed is [validate, fetch], "Successful demand");
    observed.Clear();
    Reject<ContractException>(() => run([0]));
    Expect(observed is [validate], "Failed validation admitted a fetch");
}
// A real ordered host action has its own mandatory root, independent of
// result demand. The local builder never erases the external requirement.
log.CheckRequirements(pkg, commit);
Reject<InvalidDataException>(() => sig["Make"].CheckRequirements(pkg, commit));
Reject<InvalidDataException>(() => pkg.Link([commit], []));
var appendRoute = pkg.Link([commit], [extra])[commit];
int completed = 0;
var appendRunner = new EntryRunner(appendRoute, (binding, _) =>
{
    if (binding.Contract.Name != audit || binding.Scope != "journal") throw new Exception("Wrong host scope");
    completed++;
    return 0;
});
Expect(appendRunner.RunChecked([7]) is 7 && completed == 1, "Checked path erased ordered operation");
Expect(appendRunner.Run([7]) is 7 && completed == 2, "Prepared path erased ordered operation");
Console.WriteLine($"PASS {checks} signature, demand and authority checks");
