// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using RetainedEffects;

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
void Reject(Action invalid, string expected)
{
    try { invalid(); }
    catch (InvalidDataException e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { checks++; return; }
    throw new Exception($"Expected rejection containing {expected}");
}

var rates = new SourceText(Fixtures.Rates, "Rates.gv");
var api = new SourceText(Fixtures.Api, "Api.gv");
var build = new GivePackage([rates, api]);
var model = EntryPackage.Read(build.Model.Write());
var notes = model.Exports.ToDictionary(name => name, name => Advisory.Read(model, name));

// Match syntax spans to public binding metadata before inspecting retained code.
// Source spellings alone cannot establish the target of an invocation.
var tree = SyntaxTree.ParseGiveText(api);
var lets = tree.Root.DescendantNodes().OfType<LetSyntax>().ToArray();
var lambdas = lets.Where(l => l.Expression is LambdaSyntax).ToArray();
Check(lambdas.Length == 3 && lambdas.All(l => build.LocalResultAt(api.Path, l.Name.Span) == "int"),
    "Bound lambda results");
Check(build.LocalTypeAt(api.Path, lets.Single(l => l.Name.Text == "alias").Name.Span) == "int", "Bound alias");
var constant = tree.Root.Functions.Single(f => f.ConstantKeyword != null);
Check(build.ConstantAt(api.Path, constant.Name.Span)?.Number == 12 &&
    constant.DescendantNodes().OfType<InvocationSyntax>().Any(i => i.Name.Text == "Total"), "Folded initializer");
Check(notes["Api.Fixed"].Calls is [{ Target: "Api.Base" }] &&
    model.Definitions.Single(d => d.Name == "Api.Base").Plan.Steps is [{ Activity.Literal: 12 }],
    "Initializer should have no runtime loop");
Check(notes["Rates.Total"].Calls.Any(c => c.Iteration) &&
    notes["Rates.Total"].Calls.Any(c => c.Target == "Rates.Scale"), "Loop helper closure");
Check(notes["Api.Lazy"].Calls.Select(c => c.Target).ToHashSet().SetEquals(["Rates.Cost", "Rates.Scale"]) &&
    notes["Rates.Cost"].RequiredArguments is [0], "Imported call closure");
Check(notes["Api.Price"].Calls.Any(c => c.At.Body == "Api.Price" &&
    c.Arguments is [var a, var b] && a == b), "Repeated producer passed to the same helper");
Check(notes["Api.Inline"].Calls.IsEmpty && notes["Api.Inline"].Hosts.Single().Sites.Length == 2,
    "Effectful lambda should expand twice");
Check(notes["Api.Checked"].Calls.Any(c => c.Target == "Api.Positive") &&
    notes["Api.Checked"].Requires is [{ Possible: true }] && notes["Api.Record"].Requires.Length == 1,
    "Validation gates");
Check(notes["Api.Batch"].Calls.Single().Iteration &&
    notes["Api.Batch"].Hosts.Single().Sites is [{ Body: not "Api.Batch" }], "Loop effect counted twice");
Check(tree.Root.Functions.Single(f => f.Name.Text == "Hidden").DescendantNodes()
    .OfType<InvocationSyntax>().Any(i => i.Name.Text == "Cost"), "Source call before erasure");
foreach (var name in new[] { "Api.Lazy", "Api.Capture" })
    Check(notes[name].Hosts.Single(h => h.Contract.Name == "host.Api.Spare").Possible == false, name);
Check(notes["Api.Hidden"].Calls.IsEmpty && notes["Api.Hidden"].Hosts.Length == 2 &&
    notes["Api.Hidden"].Hosts.All(h => !h.Possible), "Dormant declarations pruned from link requirements");

// The caller supplies an independent allowlist. Never construct authority from
// the requirements being analyzed. Bindings must also match resource and groups.
HostBinding source = new(new("host.Api.Source", ["int"], "int", Effect.Read));
HostBinding spare = new(new("host.Api.Spare", ["int"], "int", Effect.Read));
HostBinding append = new(new("host.Api.Append", ["int"], "int", Effect.Ordered, "ledger"), "ledger-state");
HostBinding post = new(new("host.Api.Post", ["int"], "int", Effect.Ordered, "journal", ["beta", "alpha"]), "journal-state");
var linked = model.Link(model.Exports, [source, spare, append, post]);
Reject(() => model.Link(["Api.Lazy"], [source]), "host.Api.Spare");
Reject(() => model.Link(["Api.Hidden"], []), "Missing or incompatible");
Reject(() => model.Link(["Api.Batch"], [append with { Scope = null }]), "receiver");
Reject(() => model.Link(["Api.Grouped"], [post with { Contract = post.Contract with { Groups = ["alpha"] } }]),
    "host.Api.Post");
Reject(() => model.Link(["Api.Lazy"], [source, spare with { Contract = spare.Contract with { Effect = Effect.Pure } }]),
    "host.Api.Spare");
Check(linked["Api.Lazy"].Bindings.Count == 2 && linked["Api.Fixed"].Bindings.IsEmpty, "Excess authority");
Check(notes["Api.Grouped"].Hosts.Single().Contract is
    { Effect: Effect.Ordered, Resource: "journal", Groups: ["alpha", "beta"] }, "Lost ordered groups");

foreach (var note in notes.Values)
{
    string uses = string.Join(", ", note.Hosts.Select(h =>
        $"{h.Contract.Name} ({h.Contract.Effect}, {(h.Possible ? "possible" : "dormant")})"));
    Console.WriteLine($"{note.Entry} -> [{string.Join(", ", note.Calls.Select(c => c.Target))}]  uses [{uses}]");
}

// Both schedulers must preserve observed order and exact attempt counts.
// Null result denotes an expected contract failure before an ordered call.
void Run(string name, int input, int? expected, params string[] events)
{
    foreach (bool prepared in new[] { false, true })
    {
        var trace = new List<string>();
        var runner = new EntryRunner(linked[name], (binding, args) =>
        {
            int n = (int)args[0];
            var op = binding.Contract.Name;
            trace.Add($"{op}({n})");
            Check(notes[name].Hosts.Any(h => h.Possible && h.Contract.Name == op), "Dispatch absent from summary");
            return op switch
            {
                "host.Api.Source" => n + 1,
                "host.Api.Append" or "host.Api.Post" => n,
                _ => throw new Exception($"Unexpected host {op}")
            };
        });
        try
        {
            var result = prepared ? runner.Run([input]) : runner.RunChecked([input]);
            Check((int)result == expected, $"Unexpected {name} result");
        }
        catch (ContractException) when (expected == null) { checks++; }
        Check(trace.SequenceEqual(events), $"{name}({input}) observed [{string.Join(", ", trace)}]");
    }
}

Run("Api.Fixed", 2, 14);
Run("Rates.Total", 4, 12);
Run("Api.Lazy", 3, 9, "host.Api.Source(3)");
Run("Api.Hidden", 3, 3);
Run("Api.Price", 3, 13, "host.Api.Source(3)");
Run("Api.Capture", 3, 11, "host.Api.Source(3)");
Run("Api.Inline", 3, 8, "host.Api.Source(3)", "host.Api.Source(3)");
Run("Api.Dormant", 3, 1);
Run("Api.Dormant", -3, -2, "host.Api.Source(-3)");
Run("Api.Record", 0, null);
Run("Api.Record", 4, 12, "host.Api.Append(4)");
Run("Api.Checked", 0, null);
Run("Api.Checked", 7, 7, "host.Api.Append(7)");
Run("Api.Grouped", 2, 2, "host.Api.Post(2)");
Run("Api.Batch", 0, 0);
Run("Api.Batch", 3, 3, "host.Api.Append(0)", "host.Api.Append(1)", "host.Api.Append(2)");

void BadSource(string body, string diagnostic) => Reject(() =>
    new GivePackage([new("namespace Bad; read int Rate(); " + body, "Bad.gv")]), diagnostic);
BadSource("private const int K=Rate(); public int Run(){return K;}", "GV2015");
// A plain read helper expands into its caller. The read contract still
// needs an explicit binding, and the summary must name the actual hook.
const string rate = "host.Sample.Rate";
const string use = "Sample.Run";
var helperRead = EntryPackage.Read(new GivePackage([new("namespace Sample; read int Rate(); " +
    "private int Helper(){return Rate();} public int Run(){return Helper();}", "Sample.gv")]).Model.Write());
var readSummary = Advisory.Read(helperRead, use);
Check(readSummary.Calls.IsEmpty && readSummary.Hosts is
    [{ Contract: { Name: rate, Effect: Effect.Read }, Possible: true, Sites: [{ Body: use }] }],
    "Expanded helper lost its read site");
Reject(() => helperRead.Link([use], []), rate);
Reject(() => helperRead.Link([use], [new HostBinding(new(rate, [], "int", Effect.Pure))]), rate);
var route = helperRead.Link([use], [new HostBinding(new(rate, [], "int", Effect.Read))])[use];
int readCount = 0;
var readRunner = new EntryRunner(route, (binding, arguments) =>
{
    Check(binding.Contract.Name == rate && arguments.Length == 0, "Unexpected expanded provider");
    readCount++;
    return 23;
});
Check(readRunner.RunChecked([]).Equals(23) && readCount == 1, "Checked helper read");
Check(readRunner.Run([]).Equals(23) && readCount == 2, "Prepared helper read");
BadSource("public int Run(){return Unknown();}", "MS5106");
BadSource("private bool Test(int x){return Rate()>0;} private record R{int x; requires Test;} public int Run(){return 1;}", "GV4003");

// Legacy checked models can describe an externally implemented Pure hook.
// Keep its transitive declaration even when its entire caller is dormant.
var unknown = Plan.Create([new Activity(1, Form.Apply, "host.External", "int", [], [], [])], 1);
var skip = Plan.Create([new Activity(1, Form.Apply, "call.Legacy.Hidden", "int", [], [], []),
    new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: 9)], 2);
var legacy = new EntryPackage([new("Legacy.Hidden", unknown), new("Legacy.Use", skip)], ["Legacy.Use"]);
Check(Advisory.Read(legacy, "Legacy.Use").Hosts is [{ Contract.Effect: Effect.Pure, Possible: false }],
    "A Pure host claim disappeared");
Reject(() => legacy.Link(["Legacy.Use"], []), "host.External");
Console.WriteLine($"PASS {checks} retained effect checks");
