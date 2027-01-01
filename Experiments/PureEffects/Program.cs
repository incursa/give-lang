// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using PureEffects;
using RetainedEffects;
using static PureEffects.Boundaries;

using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("PureEffects.Study.gv")!);
string source = reader.ReadToEnd();
GivePackage Compile(string text) => new([new SourceText(text, "Study.gv")]);
var bytes = Compile(source).Model.Write();
var model = EntryPackage.Read(bytes);
Check(model.Write().SequenceEqual(bytes), "Unstable checked model");
const string read = "host.Study.ReadFee", log = "host.Study.Log";
var fee = new HostBinding(new(read, ["int"], "int", Effect.Read));
var journal = new HostBinding(new(log, ["text"], "int", Effect.Ordered, "journal"), "sink");
var linked = model.Link(model.Exports, [fee, journal]);
var notes = model.Exports.ToDictionary(n => n, n => Advisory.Read(model, n));
var inference = new Inference(model);
const string both = "Study.Both", first = "Study.First", neither = "Study.Neither";
const string add = "Study.Add", refresh = "Study.Refresh", ignore = "Study.Ignore";

int runs = 0;
void Run(string name, int? input, object expected, params string[] events) =>
    VerifyRun(linked[name], notes[name], input, expected, events);

void VerifyRun(LinkedEntry route, Advisory note, int? input, object expected, params string[] events)
{
    string name = note.Entry;
    foreach (bool prepared in new[] { false, true })
    {
        var trace = new List<string>();
        var runner = new EntryRunner(route, (binding, args) =>
        {
            string op = binding.Contract.Name;
            Check(note.Hosts.Any(h => h.Contract.Name == op && h.Possible), name);
            trace.Add($"{op}({args[0]})");
            return op switch
            {
                read => (int)args[0] * 10,
                log => 1,
                _ => throw new Exception("Unapproved operation")
            };
        });
        object[] args = input is int n ? [n] : [];
        var limit = new IterationOptions(4);
        object result;
        try { result = prepared ? runner.Run(args, default, limit) : runner.RunChecked(args, default, limit); }
        catch (Exception error) when (expected is Type) { result = error.GetType(); }
        Check(result.Equals(expected) && trace.SequenceEqual(events),
            $"{name}({input}) returned {result} with [{string.Join(", ", trace)}]");
        runs++;
    }
}

// Actual producer identities are qualified by the caller frame definition.
// No slot or effect row evaluates a host operation.
Producer[] Fees(string entry) => [.. notes[entry].Hosts.Single(h => h.Contract.Name == read)
    .Sites.Select(site => new Producer(site, read))];
void Compare(string entry, Application app, int calls, int inputs)
{
    var actual = notes[entry].Hosts.Where(h => h.Possible).Select(h => h.Contract.Name);
    var sites = Fees(entry).Where(p => p.Slot.Possible).ToHashSet();
    // In this fixture each read callback has exactly one unconditional
    // read site. An effect set alone never predicts invocation counts.
    Check(app.Inputs.IsSubsetOf(sites) && sites.Count == inputs + calls * app.CallbackUses.Count,
        $"Unaccounted producer in {entry}");
    Check(app.Possible.SetEquals(actual) && app.Inputs.Count == inputs && app.Invocations.Count == calls,
        $"Inconsistent demand for {entry}");
}

var shared = inference.Map(both, add, null, null, Fees("Study.Shared").Single());
var repeated = inference.Map(both, refresh, null, null, Fees("Study.Repeated").Single(p => !p.Slot.Possible));
var ignored = inference.Map(both, ignore, null, null, Fees("Study.Ignored").Single());
var selected = inference.Map(first, refresh, null, null, null);
var skipped = inference.Map(neither, refresh, null, null, null);
Compare("Study.Shared", shared, 2, 1);
Compare("Study.Repeated", repeated, 2, 0);
Compare("Study.Ignored", ignored, 2, 0);
Compare("Study.Select", selected, 1, 0);
Compare("Study.Skip", skipped, 0, 0);
Check(shared.CallbackUses.IsEmpty && repeated.CallbackUses.SetEquals([read]) &&
      shared.Possible.SetEquals(repeated.Possible), "Equal names hid different origins");
var alias = Fees("Study.AliasedInputs").Single();
var distinct = Fees("Study.DistinctInputs");
Compare("Study.AliasedInputs", inference.Map(both, ignore, alias, alias, null), 2, 1);
Compare("Study.DistinctInputs", inference.Map(both, ignore, distinct[0], distinct[1], null), 2, 2);
Run("Study.Shared", 2, 45, $"{read}(2)");
Run("Study.Repeated", 2, 50, $"{read}(2)", $"{read}(3)");
Run("Study.Ignored", 2, 5);
Run("Study.Select", 2, 20, $"{read}(2)");
Run("Study.Skip", 2, 0);
Run("Study.AliasedInputs", 2, 40, $"{read}(2)");
Run("Study.DistinctInputs", 2, 40, $"{read}(2)", $"{read}(2)");

// An optional body assertion, a callback ceiling and the caller's own
// dependencies are independent checks. A wide ceiling grants no authority.
shared.Callback.AssertPure();
Reject(repeated.Callback.AssertPure, "host dependency");
Reject(Bound.Infer(notes["Study.Actual"]).AssertPure, "host dependency");
Reject(Bound.Infer(notes["Study.Ignored"]).AssertPure, "host dependency");
Reject(Bound.Infer(notes["Study.Publish"]).AssertPure, "host dependency");
var broad = new Bound([read], [0, 1]);
var narrow = new Bound([], [0]);
var instance = inference.Map(first, ignore, null, null, null, broad);
Check(instance.Possible.IsEmpty, "Unused allowance introduced demand");
Reject(() => inference.Map(neither, refresh, null, null, null, narrow), "widens");
Reject(() => inference.Map(first, add, null, null, null, narrow), "widens");
Reject(() => inference.Map(first, "Study.Unknown", null, null, null), "Unknown");
Reject(() => inference.Map(first, "Study.Notify", null, null, null), "at most read");
Reject(() => model.Link(["Study.Ignored"], []), read);
Reject(() => model.Link(["Study.Project"], []), read);
Reject(() => model.Link(["Study.Publish"], [journal with { Scope = null }]), "receiver");
Run("Study.DroppedFault", 0, 0);
Run("Study.Actual", 2, 20, $"{read}(2)");
Run("Study.Forced", 2, 2, $"{log}(entered)");
Check(!notes["Study.Project"].Hosts.Single().Possible && notes["Study.Check"].Requires.Any(g => g.Possible),
    "Missing projection or validator evidence");
Run("Study.Project", -1, -1);
Run("Study.Check", 2, 2, $"{read}(2)");
Run("Study.Check", -1, typeof(ContractException), $"{read}(-1)");
var edited = EntryPackage.Read(Compile(source.Replace("return spare>0;", "return value>0;")).Model.Write());
Check(!Advisory.Read(edited, "Study.Check").Hosts.Single().Possible, "Stale validator demand");
Reject(() => edited.Link(["Study.Check"], []), read);

// Closed log data is an ordinary record payload. Only an independently
// authorized, ordered invocation sends a message to the in-memory test sink.
Check(model.Definitions.All(d => d.Name != "Study.Build") &&
      model.Definitions.Single(d => d.Name == "Study.Saved").Plan.Steps
          .All(s => s.Activity.Name is "Const" or "Text" or "Record") &&
      notes["Study.Message"].Hosts.IsEmpty && notes["Study.Result"].Hosts.IsEmpty, "Builder survived");
Run("Study.Result", null, 49);
Run("Study.Message", null, "square 49");
Run("Study.Publish", null, 49, $"{log}(square 49)");
Reject(() => Compile(source + "\nprivate const int Ghost=Log(\"trial\");"), "GV2015");
// A lexical callback can delegate the read to a plain helper. Check the
// emitted caller and its actual demand, including the unused callback.
var indirect = EntryPackage.Read(Compile(source.Replace("=>ReadFee(x);", "=>Refresh(x,0);")).Model.Write());
foreach (var (name, value, events) in new (string, int, string[])[]
{
    ("Study.Repeated", 50, [$"{read}(2)", $"{read}(3)"]),
    ("Study.Select", 20, [$"{read}(2)"]),
    ("Study.Skip", 0, [])
})
{
    var note = Advisory.Read(indirect, name);
    var claim = note.Hosts.Single();
    Check(claim.Contract.Name == read && claim.Contract.Effect == Effect.Read &&
        claim.Sites.Count(site => site.Possible) == events.Length &&
        note.Calls.All(edge => edge.Target != refresh), "Wrong read expansion in " + name);
    Reject(() => indirect.Link([name], []), read);
    VerifyRun(indirect.Link([name], [fee])[name], note, 2, value, events);
}

Bound.Infer(notes["Study.Divide"]).AssertPure();
Bound.Infer(notes["Study.Triangular"]).AssertPure();
Run("Study.Divide", 2, 5);
Run("Study.Divide", 0, typeof(DivideByZeroException));
Run("Study.Triangular", 4, 6);
Run("Study.Triangular", 5, typeof(IterationLimitException));
Bound.Infer(notes["Study.Advance"]).AssertPure();
var transition = new EntryRunner(linked["Study.Advance"], (_, _) => throw new Exception("Ambient call"));
foreach (bool prepared in new[] { false, true })
{
    Check(Reduce(transition, prepared, 1, ref runs) == Outcome.Success, "Expected exit");
    Check(Reduce(transition, prepared, 0, ref runs) == Outcome.Failure, "Expected checked failure");
    Check(Reduce(transition, prepared, 2, ref runs) == Outcome.Divergence, "Expected cycle");
}
Builders();
Console.WriteLine($"PASS {model.Exports.Length} checked entries, {runs} executions across both runners");
Console.WriteLine("PASS effect substitution, aliases, callback bounds, storage, outcomes and log isolation");
