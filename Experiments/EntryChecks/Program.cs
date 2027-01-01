// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;
using Monad.Computation;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static T Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T failure) { return failure; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static Activity Arg(int id, string type = "int") => new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
static Activity Const(int id, int value) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
static Activity Op(int id, string name, params int[] args) => new(id, Form.Apply, name, "int", [.. args], [], []);
static Activity Select(int id, int flag, int yes, int no) => new(id, Form.Select, "Select", "int", [flag, yes, no], [], []);
static Activity Ordered(int id, string name, string resource, int input) =>
    Op(id, name, input) with { Effect = Effect.Ordered, Resource = resource };

static LinkedEntry Link(Plan plan, params NamedPlan[] definitions)
{
    var registry = new EntryRegistry([new("App.Main", plan), .. definitions]);
    var requirements = registry.Analyze("App.Main").Requirements;
    return registry.Link(["App.Main"], [.. requirements.Select(c => new HostBinding(c, c.Resource))])["App.Main"];
}

static object Unexpected(HostBinding binding, object[] args) => throw new Exception(binding.Contract.Name);

// The helper can use either field. Static analysis includes both, but an invocation
// must force exactly one. The chosen measurement is consumed twice and computed once.
var math = new NamedPlan("Math.Score", Plan.Create([
    Arg(1), Arg(2), Arg(3), Select(4, 1, 2, 3), Op(5, "host.Measure", 4), Op(6, "Add", 5, 5)
], 6));
var routes = Enumerable.Range(0, 100).Select(i => new NamedPlan($"Api.Route{i}", Plan.Create([
    Arg(1), Arg(2), Ordered(3, "host.Auth", "access", 1),
    Op(4, "host.Header", 1) with { Effect = Effect.Read },
    Op(5, "host.Body", 1) with { Effect = Effect.Read },
    Op(6, "call.Math.Score", 2, 4, 5) with { After = [3] },
    Const(7, i), Op(8, "Add", 6, 7),
    Ordered(9, "host.Finish", "audit", 1) with { After = [8] }
], 8))).ToArray();
var registry = new EntryRegistry([math, .. routes]);
var linked = registry.Link([.. routes.Select(r => r.Name)], [
    new(new("host.Auth", ["int"], "int", Effect.Ordered, "access"), "sharedAccess"),
    new(new("host.Header", ["int"], "int", Effect.Read)),
    new(new("host.Body", ["int"], "int", Effect.Read)),
    new(new("host.Measure", ["int"], "int", Effect.Pure)),
    new(new("host.Finish", ["int"], "int", Effect.Ordered, "audit"), "sharedAudit")
]);
int auth = 0, headers = 0, bodies = 0, measured = 0, finished = 0;
object Dispatch(HostBinding binding, object[] args)
{
    int n = (int)args[0];
    switch (binding.Contract.Name)
    {
        case "host.Auth":
            Check(binding.Scope == "sharedAccess", "Lost authorization scope");
            Interlocked.Increment(ref auth);
            if (n < 0) throw new UnauthorizedAccessException();
            return 1;
        case "host.Header":
            Interlocked.Increment(ref headers);
            return n;
        case "host.Body":
            Interlocked.Increment(ref bodies);
            return n == 13 ? throw new InvalidDataException("bad body") : checked(n + 100);
        case "host.Measure":
            Interlocked.Increment(ref measured);
            return n;
        case "host.Finish":
            Check(binding.Scope == "sharedAudit", "Lost completion scope");
            Interlocked.Increment(ref finished);
            return n == 17 ? throw new IOException("completion") : 0;
        default: return Unexpected(binding, args);
    }
}
var engines = routes.Select(r => new EntryRunner(linked[r.Name], Dispatch)).ToArray();
var first = engines[0];
Throws<InvalidDataException>(() => first.Run([1, "bad"]));
Throws<OperationCanceledException>(() => first.Run([1, 1], new(true)));
Check(auth == 0, "Preflight admitted work");
Throws<UnauthorizedAccessException>(() => first.Run([-1, 0]));
Check(auth == 1 && bodies + headers + measured + finished == 0, "Authorization failed open");
Check(first.Run([13, -1]) is 26 && bodies == 0, "Dormant body forced");
Throws<InvalidDataException>(() => first.Run([13, 0]));
Check(finished == 1 && measured == 1, "After ignored a failed operand");
Throws<IOException>(() => first.Run([17, 1]));
Check(auth == 4 && finished == 2, "Completion root bypassed");

Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
{
    int route = i % 100, input = 1000 + i, flag = i / 100 % 2;
    int expected = checked(2 * (input + (flag == 0 ? 100 : 0)) + route);
    Check((int)engines[route].Run([input, flag]) == expected, "Shared request state");
});
Check((auth, headers, bodies, measured, finished) == (404, 202, 201, 402, 402), "Wrong occurrence counts");

// Hidden partial argument, repeated calls versus repeated references, and checked arithmetic.
var lazy = Link(Plan.Create([Const(1, 1), Const(2, 0), Op(3, "Div", 1, 2),
    Op(4, "call.Math.Score", 1, 1, 3), Op(5, "call.Math.Score", 1, 1, 3), Op(6, "Add", 4, 5)], 6), math);
Check(new EntryRunner(lazy, Dispatch).Run([]) is 4 && measured == 404, "Distinct calls merged");
var add = new EntryRunner(Link(Plan.Create([Arg(1, "long"), Arg(2, "long"),
    Op(3, "Add", 1, 2) with { Type = "long" }], 3)), Unexpected);
Throws<OverflowException>(() => add.Run([long.MaxValue, 1L]));
Check(add.Run([-8L, 4L]) is -4L, "Int64 result type");
Throws<OverflowException>(() => first.Run([int.MaxValue, 1]));
Throws<DivideByZeroException>(() => new EntryRunner(Link(Plan.Create([Const(1, 0), Op(2, "Div", 1, 1)], 2)), Unexpected).Run([]));

// Constructor must validate a forged binding, including one for an unused argument.
var root = linked["Api.Route0"];
Throws<InvalidDataException>(() => new EntryRunner(root with { Bindings = root.Bindings.Remove("host.Body") }, Dispatch));
var lie = root.Bindings["host.Body"].Contract with { Effect = Effect.Pure };
Throws<InvalidDataException>(() => new EntryRunner(root with { Bindings = root.Bindings.SetItem("host.Body", new(lie)) }, Dispatch));
Throws<InvalidDataException>(() => new EntryRunner(lazy, (_, _) => 1L).Run([]));

SettledRoots();
OrderChecks();
EffectChecks.Test();
await AsyncScopeChecks.Run();
await AsyncDemandChecks.Run();
await AsyncRecordChecks.Run();
await AsyncVisitChecks.Run();
Console.WriteLine("PASS asynchronous scope, demand, observation, projection, publication and visit checks");
ReceiverChecks.Test();
RecordResultChecks.Test();
PrivateFieldChecks.Test();
TransformRecordChecks.Test();
PrimitiveAdmissionChecks.Test();
ValuePositionChecks.Test();
SnapshotChecks();
RevisionChecks();
IntegerChecks();
DeepChecks();
SchedulerDifferentials();
Console.WriteLine("PASS 100 routes, 400 requests, lazy calls, checked math, authorization, completion, isolation and registry updates");

// A ready result still owes every independent completion, including
// one which was already demanded as an input to another root.
static void SettledRoots()
{
    object input = new System.Text.Rune(0x1f686);
    var identity = new EntryRunner(Link(Plan.Create([Arg(1, "char")], 1)), Unexpected);
    var log = new ApplicationLog();
    var meter = new CheckedWorkMeter(new(1, 0, 0), 4);
    var copy = identity.RunObserved([input], log);
    var other = identity.RunChecked([input], default, null, meter);
    Check(input.Equals(copy) && input.Equals(other) && !ReferenceEquals(input, copy) &&
        !ReferenceEquals(input, other) && !ReferenceEquals(copy, other), "Input box escaped");
    Check(log.Events.Count == 0 && meter.Used == new CheckedWork(1, 0, 0) && meter.OutputUsed == 4,
        "A ready argument changed the work or trace");
    Throws<CheckedWorkLimitException>(() => identity.RunChecked([input], default, null, new(new(0, 0, 0))));
    Throws<CheckedWorkLimitException>(() => identity.RunChecked([input], default, null, new(new(1, 0, 0), 3)));
    Throws<InvalidDataException>(() => identity.Run([17]));
    Throws<InvalidDataException>(() => identity.RunChecked([17]));
    Throws<OperationCanceledException>(() => identity.Run([input], new(true)));
    Throws<OperationCanceledException>(() => identity.RunChecked([input], new(true)));

    var finish = Ordered(2, "host.Finish", "audit", 1);
    foreach (bool prepared in new[] { false, true })
    {
        using var stop = new CancellationTokenSource();
        int calls = 0;
        var error = new IOException("finish");
        object Audit(HostBinding _, object[] args)
        {
            calls++;
            int n = (int)args[0];
            if (n < 0) throw error;
            if (n == 0) stop.Cancel();
            return n;
        }
        var direct = new EntryRunner(Link(Plan.Create([Arg(1), finish], 1)), Audit);
        var shared = new EntryRunner(Link(Plan.Create([Arg(1), finish, Op(3, "Add", 2, 1)], 3)), Audit);
        object Run(EntryRunner runner, int n) => prepared
            ? runner.Run([n], stop.Token) : runner.RunChecked([n], stop.Token);
        Check(Run(direct, 3) is 3 && Run(shared, 3) is 6 && calls == 2, "Missing or repeated completion");
        Check(ReferenceEquals(Throws<IOException>(() => Run(direct, -1)), error) &&
              ReferenceEquals(Throws<IOException>(() => Run(shared, -1)), error) && calls == 4,
              "Lost failure on a completion root");
        var cancelled = Throws<OperationCanceledException>(() => Run(direct, 0));
        Check(cancelled.CancellationToken == stop.Token && calls == 5, "Missed cancellation after host");
    }
}

static void OrderChecks()
{
    Activity Write(int id, string op, params string[] groups) =>
        Ordered(id, op, "pair", 1) with { Groups = [.. groups] };
    var order = Link(Plan.Create([
        Arg(1), Write(2, "host.A", "x"), Write(3, "host.B", "y"),
        Write(4, "host.Skip", "x") with { Guards = [-1] },
        Write(5, "host.Join", "x", "y"),
        Ordered(6, "host.Other", "other", 1)
    ], 1));
    List<string> calls = [];
    bool fail = false;
    var engine = new EntryRunner(order, (binding, _) =>
    {
        string name = binding.Contract.Name;
        calls.Add(name);
        if (fail && name == "host.A") throw new IOException("A");
        return 1;
    });
    Check(engine.Run([1]) is 1 && calls.Count == 4 && calls.Contains("host.Other") &&
          calls.Contains("host.A") && calls.Contains("host.B") &&
          calls.IndexOf("host.Join") > Math.Max(calls.IndexOf("host.A"), calls.IndexOf("host.B")), "Skipped grouped claim");
    calls.Clear();
    fail = true;
    Throws<IOException>(() => engine.Run([1]));
    Check(calls.Order().SequenceEqual(["host.A", "host.B", "host.Other"]),
        "Failed predecessor hidden by skip or sibling abandoned");

    // A false guard suppresses its After edge. Failure in the result must
    // neither reissue a failed shared read nor suppress an independent root.
    var gated = Link(Plan.Create([
        Arg(1), Op(2, "host.Fail", 1) with { Effect = Effect.Read },
        Ordered(3, "host.Conditional", "first", 1) with { Guards = [1], After = [2] },
        Ordered(4, "host.Drain", "second", 1),
        Op(5, "Add", 2, 2) with { Guards = [1] }, Select(6, 1, 5, 1)
    ], 6));
    var error = new InvalidDataException("shared failure");
    var gates = new EntryRunner(gated, (binding, _) =>
    {
        calls.Add(binding.Contract.Name);
        return binding.Contract.Name == "host.Fail" ? throw error : 0;
    });
    calls.Clear();
    Check(gates.Run([0]) is 0 && calls is ["host.Drain"], "False guard demanded a prerequisite");
    calls.Clear();
    Check(ReferenceEquals(error, Throws<InvalidDataException>(() => gates.Run([1]))) &&
        calls.Order().SequenceEqual(["host.Drain", "host.Fail"]), "Duplicate failure or missed completion");

    var chain = Link(Plan.Create([Arg(1), Ordered(2, "host.First", "io", 1),
        Ordered(3, "host.Second", "io", 1)], 1));
    using var stop = new CancellationTokenSource();
    calls.Clear();
    var canceled = new EntryRunner(chain, (binding, _) => { calls.Add(binding.Contract.Name); stop.Cancel(); return 1; });
    var ex = Throws<OperationCanceledException>(() => canceled.Run([1], stop.Token));
    Check(ex.CancellationToken == stop.Token && calls is ["host.First"], "Cancellation admitted a successor");
}

static void SnapshotChecks()
{
    var mutable = Link(Plan.Create([Arg(1, "bytes"), Op(2, "host.Echo", 1) with { Type = "bytes" },
        Op(3, "host.Combine", 1, 2, 2) with { Type = "bytes" }], 3));
    byte[] original = [3], reply = [7];
    object Change(HostBinding binding, object[] args)
    {
        ((byte[])args[0])[0] = 99;
        if (binding.Contract.Name == "host.Echo") return reply;
        ((byte[])args[1])[0] = 100;
        Check(((byte[])args[2])[0] == 7, "Aliased operands");
        return args[2];
    }
    var output = (byte[])new EntryRunner(mutable, Change).Run([original]);
    Check(output[0] == 7 && original[0] == 3 && reply[0] == 7, "Mutable boundary alias");
    var lines = new EntryRunner(Link(Plan.Create([Arg(1, "lines")], 1)), Unexpected);
    string[] words = ["one"];
    var detached = (string[])lines.Run([words]);
    words[0] = "two";
    Check(detached[0] == "one", "Caller owns result array");
    Throws<InvalidDataException>(() => lines.Run([new[] { "\uD800" }]));
}

static void RevisionChecks()
{
    NamedPlan Leaf(int result) => new("Math.Pick", Plan.Create([Arg(1), Arg(2)], result));
    var leaf = Leaf(1);
    var wrapper = new NamedPlan("Math.Wrap", Plan.Create([Arg(1), Arg(2), Op(3, "call.Math.Pick", 1, 2)], 3));
    var root = new NamedPlan("Api.Read", Plan.Create([Arg(1), Arg(2), Op(3, "call.Math.Wrap", 1, 2)], 3));
    var other = new NamedPlan("Api.Other", Plan.Create([Arg(1)], 1));
    var initial = new EntryRegistry([leaf, wrapper, root, other]);
    var reordered = initial.Update([other, root, wrapper, new(leaf.Name, leaf.Plan)]);
    foreach (var definition in new[] { leaf, wrapper, root, other })
        Check(ReferenceEquals(initial.Analyze(definition.Name), reordered.Analyze(definition.Name)), "Unnecessary invalidation");

    var rebuilt = reordered.Update([other, root, wrapper, Leaf(1)]);
    foreach (var definition in new[] { leaf, wrapper, root })
        Check(!ReferenceEquals(initial.Analyze(definition.Name), rebuilt.Analyze(definition.Name)), "Fresh body reused");

    EntryRunner Bind(EntryRegistry r) => new(r.Link([root.Name], [])[root.Name], Unexpected);
    var oldRunner = Bind(initial);
    var changed = initial.Update([Leaf(2), wrapper, root, other]);
    Check(ReferenceEquals(initial.Analyze(other.Name), changed.Analyze(other.Name)), "Unrelated entry invalidated");
    Check(changed.Analyze(root.Name).RequiredArguments is [1] &&
          initial.Analyze(root.Name).RequiredArguments is [0], "Stale transitive demand");
    Check(Bind(changed).Run([3, 9]) is 9 && oldRunner.Run([3, 9]) is 3, "Cross-revision execution leak");
    Throws<InvalidDataException>(() => changed.Update([wrapper, root, other]));
    Throws<InvalidDataException>(() => changed.Update([leaf with { Plan = wrapper.Plan }, wrapper, root, other]));
    Check(Bind(changed).Run([10, 20]) is 20, "Rejected replacement invalidated old snapshot");
}

static void IntegerChecks()
{
    EntryRunner Unary(string op, string input, string result) => new(Link(Plan.Create([
        Arg(1, input), Op(2, op, 1) with { Type = result }], 2)), Unexpected);
    Check(Unary("Widen", "int", "long").Run([int.MinValue]) is -2147483648L, "Sign extension");
    Check(Unary("Nonzero", "long", "int").Run([long.MinValue]) is 1, "Long truth");
    var narrow = Unary("Narrow", "long", "int");
    Check(narrow.Run([42L]) is 42, "Narrow type");
    Throws<OverflowException>(() => narrow.Run([long.MaxValue]));
    var bits = new EntryRunner(Link(Plan.Create([
        Const(1, 1), Const(2, -1), Op(3, "Const64", 1, 2) with { Type = "long" },
        Op(4, "RotateLeft", 3, 1) with { Type = "long" },
        Op(5, "BitXor", 3, 4) with { Type = "long" }
    ], 5)), Unexpected);
    Check(bits.Run([]) is 0x200000001L, "Const64 low half, rotate and xor");
    var shift = new EntryRunner(Link(Plan.Create([Arg(1), Arg(2), Op(3, "Shl", 1, 2)], 3)), Unexpected);
    Throws<ArgumentOutOfRangeException>(() => shift.Run([1, 32]));
}

static void DeepChecks()
{
    // 64 definitions with 256 slots each. No recursive CLR activation per dependency.
    var definitions = new List<NamedPlan>();
    for (int i = 0; i < 64; i++)
    {
        List<Activity> nodes = [Arg(1), Op(2, i == 0 ? "Copy" : $"call.F.N{i - 1}", 1)];
        for (int id = 3; id <= 256; id++) nodes.Add(Op(id, "Copy", id - 1));
        definitions.Add(new($"F.N{i}", Plan.Create([.. nodes], 256)));
    }
    var entry = new EntryRegistry([.. definitions]).Link(["F.N63"], [])["F.N63"];
    Check(new EntryRunner(entry, Unexpected).Run([123]) is 123, "Deep lazy forwarding");
}

static void SchedulerDifferentials()
{
    var pick = new NamedPlan("Math.Pick", Plan.Create([Arg(1), Arg(2), Arg(3), Select(4, 1, 2, 3)], 4));
    string[] operations = ["Add", "Sub", "Mul", "Div", "Mod", "BitAnd", "Shl", "Require"];
    int[] edges = [int.MinValue, -1, 0, 1, 13, 31, 32, int.MaxValue];
    var rng = new Random(51423);
    int checks = 0, successes = 0, joins = 0;
    for (int sample = 0; sample < 64; sample++)
    {
        List<Activity> steps = [Arg(1), Arg(2), Arg(3), Const(4, 0), Const(5, 1),
            Op(6, "host.Read", 2) with { Effect = Effect.Read },
            Op(7, "host.Read", 3) with { Effect = Effect.Read }];
        var available = Enumerable.Range(1, 7).ToList();
        int Next() => available[rng.Next(available.Count)];
        for (int k = 0; k < 12; k++)
        {
            int id = steps.Count + 1;
            int left = Next(), right = Next(), flag = Next();
            string operation = operations[rng.Next(operations.Length)];
            if (k % 3 == 0)
            {
                steps.Add(Op(id, operation, left, right) with { Guards = [flag] });
                steps.Add(Op(id + 1, "Copy", Next()) with { Guards = [-flag] });
                steps.Add(Select(id + 2, flag, id, id + 1));
            }
            else if (k % 3 == 1) steps.Add(Op(id, "call.Math.Pick", flag, left, right));
            else steps.Add(Op(id, operation, left, right) with { After = [Next()] });
            available.Add(steps.Count);
        }
        int last = steps.Count;
        steps.Add(Ordered(last + 1, "host.A", "scope", Next()) with { Groups = ["a"], Guards = [1] });
        steps.Add(Ordered(last + 2, "host.B", "scope", Next()) with { Groups = ["b"] });
        steps.Add(Ordered(last + 3, "host.Join", "scope", last) with { Groups = ["a", "b"] });
        steps.Add(Ordered(last + 4, "host.Drain", "other", 1));
        var plan = Link(Plan.Create([.. steps], last), pick);
        var calls = new List<(string, int)>();
        var runner = new EntryRunner(plan, (binding, args) =>
        {
            int value = (int)args[0];
            calls.Add((binding.Contract.Name, value));
            if (value == 13 && binding.Contract.Name == "host.Read") throw new IOException("unavailable");
            return value;
        });
        foreach (int flag in new[] { 0, 1, -2 })
        foreach (int x in edges)
        foreach (int y in edges)
        {
            (object? Result, Type? Failure) Observe(bool guided)
            {
                calls.Clear();
                try { return (guided ? runner.Run([flag, x, y]) : runner.RunChecked([flag, x, y]), null); }
                catch (Exception e) when (e is ArithmeticException or ArgumentOutOfRangeException or ContractException or IOException)
                { return (null, e.GetType()); }
            }
            var expected = Observe(false);
            var effects = calls.Order().ToArray();
            var actual = Observe(true);
            Check(expected.Equals(actual),
                $"Prepared result changed for case {sample}, {flag}, {x}, {y}.");
            Check(effects.SequenceEqual(calls.Order()) && calls.Count(c => c.Item1 == "host.Drain") == 1,
                "Omitted completion or repeated a shared read.");
            int join = calls.FindIndex(c => c.Item1 == "host.Join");
            if (join >= 0)
            {
                joins++;
                var predecessors = calls.Take(join).Select(c => c.Item1).ToArray();
                Check(predecessors.Contains("host.B") && predecessors.Contains("host.A") == (flag != 0),
                    "Incorrect grouped order or skipped predecessor.");
            }
            if (actual.Failure == null) successes++;
            checks++;
        }
    }
    Check(successes > 0 && successes < checks && joins > 0, "Missing scheduler cases.");
    Console.WriteLine($"PASS {checks} prepared/reference pairs, {successes} successes and {joins} ordered joins");
}
