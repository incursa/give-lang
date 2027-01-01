// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

static Activity Parameter(int id) => new(id, Form.Argument, "Parameter", "text", [], [], [], Literal: id - 1);
static Activity Apply(int id, string op, params int[] inputs) =>
    new(id, Form.Apply, "Decimal." + op, "text", [.. inputs], [], []);

var dag = Plan.Create([
    Parameter(1), Parameter(2), Parameter(3),
    Apply(4, "Normalize", 1), Apply(5, "Add", 4, 2), Apply(6, "Mul", 4, 3), Apply(7, "Add", 5, 6)
], 7);
string wire = PlanDocument.Write([new("Build", dag)]);
var engine = new Incremental(PlanDocument.Read(Encoding.UTF8.GetBytes(wire)).Single().Plan);
string[] names = ["common", "left", "right", "total"];
string[] sources = ["5\n", "2\n", "3\n"];
List<object> history = [];
Dictionary<string, int> counts = [];

void Scenario(string name, int[] expected, string[] states, int? fail = null)
{
    var build = engine.Run(sources, fail);
    var outputs = new Dictionary<string, string?>();
    var events = new List<string[]>();
    var trace = new List<IncrementalVisit>();
    for (int index = 0; index < names.Length; index++)
    {
        int id = index + 4;
        string state = states[index];
        string value = FormattableString.Invariant($"{expected[index]}\n");
        Check(build.Published[id] == value, $"{name}: wrong {names[index]} publication");
        outputs[names[index]] = build.Published[id];
        if (state is "published" or "unchanged" or "failed") trace.Add(new(id, "start"));
        trace.Add(new(id, state, state == "failed" ? "injected" : null));
    }
    Check(build.Trace.SequenceEqual(trace), $"{name}: unexpected action trace");
    Check(build.Result == (fail == null ? outputs["total"] : null), $"{name}: stale or missing result");
    foreach (var visit in build.Trace)
    {
        counts[visit.State] = counts.GetValueOrDefault(visit.State) + 1;
        if (visit.State is not ("skipped" or "blocked"))
            events.Add([names[visit.Id - 4], visit.State]);
    }
    string[] Matching(string state) =>
        [.. build.Trace.Where(v => v.State == state).Select(v => names[v.Id - 4])];
    history.Add(new { name, inputs = sources.ToArray(), outputs, result = build.Result, events,
        skipped = Matching("skipped"), blocked = Matching("blocked"), failed = Matching("failed") });
}

string[] clean = ["published", "published", "published", "published"];
string[] idle = ["skipped", "skipped", "skipped", "skipped"];
Scenario("clean", [5, 7, 15, 22], clean);
Scenario("noop", [5, 7, 15, 22], idle);
sources[1] = "4\n";
Scenario("left-change", [5, 9, 15, 24], ["skipped", "published", "skipped", "published"]);
sources[0] = "7\n";
Scenario("shared-change", [7, 11, 21, 32], clean);
sources[0] = "007\n";
Scenario("restat", [7, 11, 21, 32], ["unchanged", "skipped", "skipped", "skipped"]);
Scenario("restat-noop", [7, 11, 21, 32], idle);
sources[2] = "4\n";
Scenario("failure", [7, 11, 21, 32], ["skipped", "skipped", "failed", "blocked"], fail: 6);
Scenario("retry", [7, 11, 28, 39], ["skipped", "skipped", "published", "published"]);
Scenario("final-noop", [7, 11, 28, 39], idle);
Adversarial(dag);
var invoices = InvoiceChecks.Test();
var groups = GroupChecks.Test();
Console.WriteLine(args switch
{
    [] => JsonSerializer.Serialize(new { plan = JsonElement.Parse(wire), names, counts, history }),
    ["--invoice"] => JsonSerializer.Serialize(invoices),
    ["--groups"] => JsonSerializer.Serialize(groups),
    _ => throw new ArgumentException("Expected no arguments, --invoice or --groups")
});

static void Check(bool ok, string claim)
{
    if (!ok) throw new InvalidOperationException(claim);
}

static void Adversarial(Plan dag)
{
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected preflight failure");
    }

    var normalize = Apply(2, "Normalize", 1);
    var extra = Apply(3, "Normalize", 1);
    foreach (var unsupported in new[]
    {
        extra with { Effect = Effect.Read }, extra with { Effect = Effect.Ordered, Resource = "log" },
        extra with { Guards = [1] }, extra with { Name = "unbound" },
        extra with { Inputs = [1, 2] }, extra with { Type = "int" }
    })
    {
        var shape = Plan.Create([Parameter(1), normalize, unsupported], 2);
        Reject(() => new Incremental(shape).Run(["1\n"]));
    }

    var twice = new Incremental(Plan.Create([Parameter(1), normalize, Apply(3, "Add", 2, 2), extra with { Id = 4 }], 3));
    Reject(() => twice.Run([]));
    var cold = twice.Run(["1\n"], 2);
    Check(cold.Result == null && cold.Published.IsEmpty &&
          cold.Trace is [{ State: "start" }, { State: "failed" }, { State: "blocked" }], "Cold failure");
    Check(twice.Run(["1\n"]).Result == "2\n", "Shared operand retry");
    foreach (var bad in new[] { "1", "1\0\n", "2147483648\n", "2147483647\n" })
        Check(twice.Run([bad]).Result == null, "Bad input or overflow returned stale output");

    var diamond = new Incremental(dag);
    string[] edited = ["5\n", "2\n", "3\n"];
    Check(diamond.Run(edited).Result == "22\n", "Initial diamond");
    edited[0] = "6\n";
    var broken = diamond.Run(edited, fail: 4);
    Check(broken.Result == null && broken.Trace.Count(v => v.State == "blocked") == 3,
        "Stale shared producer admitted a consumer");
    var partial = diamond.Run(edited, fail: 5);
    Check(partial.Result == null && partial.Published[5] == "7\n" && partial.Published[6] == "18\n",
        "Failure suppressed independent work or overwrote the failed action");
    var repaired = diamond.Run(edited);
    Check(repaired.Result == "26\n" && repaired.Trace.Where(v => v.State == "start").Select(v => v.Id)
        .SequenceEqual([5, 7]), "Retry reran valid sibling");

    var add = new Incremental(Plan.Create([Parameter(1), Parameter(2), Apply(3, "Add", 1, 2)], 3));
    Check(add.Run(["1\n", "23\n"]).Result == "24\n", "Binary arithmetic");
    Check(add.Run(["23\n", "1\n"]).Trace is [{ State: "start" }, { State: "unchanged" }], "Ordered direct keys");
    Check(add.Run(["023\n", "1\n"]).Trace is [{ State: "start" }, { State: "unchanged" }], "Raw argument spelling");

    var labels = new IncrementalRunner<string>(Plan.Create([
        Parameter(1),
        new(2, Form.Constant, "Text", "text", [], [], []) { Text = "💡e\u0301\0" },
        new(3, Form.Apply, "Join", "text", [1, 2], [], []),
        new(4, Form.Constant, "Text", "text", [], [], [3]) { Text = "" }
    ], 4), "text");
    IncrementalResult<string> Label(string input, params int[] targets) =>
        labels.Run("one", [input], [.. targets], [new("Join", "one", 2, (_, values) =>
            values[0] == "bad" ? throw new InvalidDataException() : values[0] + values[1])]);
    Check(Label("bad", 2).Targets[2] == "💡e\u0301\0", "Unused action forced by a constant");
    var greeting = Label("Hi", 3, 4);
    Check(greeting.Targets[3] == "Hi💡e\u0301\0" && greeting.Targets[4] == "", "String publication");
    Check(Label("Hi", 4).Trace is [{ Id: 3, State: "skipped" }], "Equal string key");
    var rejected = Label("bad", 4);
    Check(!rejected.Success && rejected.Targets.IsEmpty && rejected.Published[3] == greeting.Targets[3] &&
        rejected.Trace.Last() is { Id: 4, State: "blocked" }, "String bypassed a failed predecessor");
}
