// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

int checks = 0;
void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
    checks++;
}

T Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T error) { checks++; return error; }
    throw new Exception($"Expected {typeof(T).Name} at {checks + 1}");
}

static EntryRunner Runner(EntryPackage package, string name) =>
    new(package.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host call"));

static CheckedWorkMeter Budget(long data = long.MaxValue, long visits = long.MaxValue,
    long slots = long.MaxValue, long output = long.MaxValue) => new(new(slots, visits, data), output);

static bool Eligible(EntryRunner runner) =>
    typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(runner) != null;

const string source = """
    namespace Probe;
    public int Make(int n) {
        var xs = int[]();
        for (var i = 0; i < n; i++) { xs = Append(xs, i + 3); }
        return Count(xs);
    }
    public int Closed() { return Make(7); }
    public int Aliases(int n) {
        var original = Append(int[](), 47);
        var xs = original;
        for (var i = 0; i < n; i++) { xs = Append(xs, original[0] + i); }
        return Count(original) * 10000 + Count(xs) * 100 + xs[n];
    }
    public int Shared(int n) {
        var xs = int[]();
        for (var i = 0; i < n; i++) { xs = Append(xs, Count(xs)); }
        return xs[n - 1];
    }
    public int Fail(int n) {
        var xs = int[]();
        for (var i = 0; i < n; i++) { xs = Append(xs, 10 / (3 - i)); }
        return Count(xs);
    }
    """;
var original = new GivePackage([new(source, "Probe.gv")],
    entries: ["Probe.Make", "Probe.Closed", "Probe.Aliases", "Probe.Shared", "Probe.Fail"]).Model;
var package = EntryPackage.Read(original.Write());
var make = Runner(package, "Probe.Make");
var shared = Runner(package, "Probe.Shared");
var aliases = Runner(package, "Probe.Aliases");
var fail = Runner(package, "Probe.Fail");
Check(Eligible(make) && Eligible(aliases) && Eligible(fail) && !Eligible(shared), "Give loop ownership");
foreach (int n in new[] { -1, 0, 1, 2, 12, 13, 512 })
{
    var work = Budget();
    int visits = Math.Max(0, n);
    Check((int)make.RunChecked([n], default, null, work) == visits && (int)make.Run([n]) == visits, "Give visits");
    long expected = 44L + 88L * visits + 4L * visits * visits + 44 + 4 * visits;
    Check(work.Used.DataBytes == expected && work.Used.Iterations == visits && work.OutputUsed == 4, "Logical work");
    if (n <= 0) continue;
    int answer = 10000 + (n + 1) * 100 + 46 + n;
    Check((int)aliases.RunChecked([n]) == answer && (int)aliases.Run([n]) == answer, "Alias or capture changed");
    Check((int)shared.RunChecked([n]) == n - 1 && (int)shared.Run([n]) == n - 1, "Shared state changed");
}
Reject<DivideByZeroException>(() => fail.Run([4]));
Reject<DivideByZeroException>(() => fail.RunChecked([4]));
Check((int)fail.Run([3]) == 3 && (int)fail.RunChecked([3]) == 3, "Failed invocation contaminated retry");
var closed = Runner(package, "Probe.Closed");
var recorded = Budget();
var fast = Budget();
var trace = new CheckedEntryTrace(1024);
Check((int)closed.RunRecorded(default, recorded, trace) == 7 && (int)closed.RunChecked([], default, null, fast) == 7 &&
    recorded.Used == fast.Used && recorded.DataPeak == fast.DataPeak && recorded.OutputUsed == fast.OutputUsed,
    "Nested trace altered costs");
Check(trace.Events.Where(e => e.Operation == "ColumnAppend.int").Select(e => e.Value)
    .SequenceEqual(Enumerable.Range(1, 7).Select(i => $"{44 + i * 4} bytes")), "Trace saw a private buffer");
var shortTrace = new CheckedEntryTrace(1);
Check((int)closed.RunRecorded(default, Budget(), shortTrace) == 7 && shortTrace.Truncated, "Truncated trace");

// Retained bytes let us exercise malformed seeds and the exact 1 MiB cap
// without running a quarter million visits or weakening the Give front end.
static Activity Arg(int id, string type) => new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
static Activity Op(int id, string name, string type, params int[] args) =>
    new(id, Form.Apply, name, type, [.. args], [], []);

static EntryPackage Raw(string port = "int", int depth = 0, bool extraUse = false, bool failItem = false,
    bool stop = false, bool observe = false, EntryPackage? previous = null, bool set = false)
{
    const string record = "record.Carrier.storage.bytes@unit.Raw";
    var body = ImmutableArray.CreateBuilder<Activity>();
    int Add(string name, string type, params int[] ids)
    {
        body.Add(Op(body.Count + 1, name, type, ids));
        return body.Count;
    }
    int Wrap(int id)
    {
        for (int j = 0; j < depth; j++)
            id = Add("Field.0", "bytes", Add("Record", record, id));
        return id;
    }
    body.Add(Arg(1, "bytes"));
    body.Add(Arg(2, "int"));
    body.Add(Arg(3, port));
    body.Add(new(4, Form.Constant, "Const", "int", [], [], [], Literal: stop ? 1 : 0));
    int done = Add("Truth", "bool", 4);
    int item = failItem ? Add("Div", "int", 3, 4) : 3;
    int first = Wrap(1);
    if (extraUse) Add("ColumnCount." + port, "int", first); // unused but retained
    int next = Wrap(set ? Add("ColumnSet." + port, "bytes", first, 2, item)
        : Add("ColumnAppend." + port, "bytes", first, item));
    int result = Add("IterationResult", "iteration.bytes", done, next);
    var visit = Plan.Create(body.ToImmutable(), result);
    ImmutableArray<Activity> caller = [Arg(1, "int"), Arg(2, "bytes"), Arg(3, port),
        Op(4, "Iterate.Raw.Step", "bytes", 1, 2, 3)];
    if (observe) caller = caller.Add(Op(5, "FailureCode", "int", 4));
    var main = Plan.Create(caller, caller.Length);
    return new([new("Raw.Make", main), new("Raw.Step", visit)], ["Raw.Make"], previous);
}

var deep = Raw(depth: 60);
var prior = Runner(deep, "Raw.Make");
var edited = Raw(depth: 60, extraUse: true, previous: deep);
var replaced = Runner(edited, "Raw.Make");
Check(Eligible(prior) && !Eligible(replaced) && Eligible(Runner(Raw(previous: edited), "Raw.Make")),
    "Stale step eligibility");
foreach (var runner in new[] { prior, replaced })
{
    var result = (byte[])runner.Run([9, Empty("int"), 5]);
    Check(Count("int", result) == 9 && result.SequenceEqual((byte[])runner.RunChecked([9, Empty("int"), 5])),
        "Deep retained projections");
}

(string Port, object Item)[] cases = [("int", int.MinValue), ("uint", uint.MaxValue), ("byte", (byte)255),
    ("sbyte", (sbyte)-128), ("short", short.MinValue), ("ushort", ushort.MaxValue), ("long", long.MinValue),
    ("ulong", ulong.MaxValue), ("bool", true), ("text", "abc")];
foreach (var (port, item) in cases)
{
    var typed = Runner(Raw(port), "Raw.Make");
    Check(Eligible(typed) == (Integral.Integer(port) || port is "bool" or "bit" or "char"), "Unsupported shape admitted");
    var seed = Append(port, Empty(port), item);
    var expected = seed.ToArray();
    for (int i = 0; i < 30; i++) expected = Append(port, expected, item);
    object[] argsForCall = [30, seed, item];
    var result = (byte[])typed.RunChecked(argsForCall);
    Check(expected.SequenceEqual(result) && expected.SequenceEqual((byte[])typed.Run(argsForCall)), "Typed append " + port);
    Array.Clear(result);
    Check(Count(port, seed) == 1 && expected.SequenceEqual((byte[])typed.RunChecked(argsForCall)), "Publication alias " + port);
}

var raw = Runner(Raw(), "Raw.Make");
var broken = Empty("int");
broken[8] ^= 1;
Check(broken.SequenceEqual((byte[])raw.Run([0, broken, 8])) &&
    broken.SequenceEqual((byte[])raw.RunChecked([-1, broken, 8])), "Decoded dormant seed");
Reject<InvalidDataException>(() => raw.Run([1, broken, 8]));
var invalid = Budget();
Reject<InvalidDataException>(() => raw.RunChecked([1, broken, 8], default, null, invalid));
Check(invalid.Used.DataBytes == broken.Length, "Corrupt input charge");
var firstFailure = Runner(Raw(failItem: true), "Raw.Make");
Reject<DivideByZeroException>(() => firstFailure.Run([1, broken, 8]));
Reject<DivideByZeroException>(() => firstFailure.RunChecked([1, broken, 8]));
var stop = Runner(Raw(stop: true), "Raw.Make");
Check(Count("int", (byte[])stop.Run([10, Empty("int"), 8], default, new(1))) == 1 &&
    Count("int", (byte[])stop.RunChecked([10, Empty("int"), 8], default, new(1))) == 1, "Early stop");

const int cap = TextConstants.MaxBodyBytes;
var almost = new byte[cap - 8];
Empty("int").CopyTo(almost, 0);
BinaryPrimitives.WriteInt32LittleEndian(almost.AsSpan(40), (almost.Length - 44) / 4);
var full = (byte[])raw.RunChecked([2, almost, 9]);
Check(full.Length == cap && full.SequenceEqual((byte[])raw.Run([2, almost, 9])) &&
    (int)Get("int", full, Count("int", full) - 1) == 9, "Exact cap");
var over = Budget();
Reject<InvalidDataException>(() => raw.RunChecked([3, almost, 9], default, null, over));
Reject<InvalidDataException>(() => raw.Run([3, almost, 9]));
Check(over.Used.DataBytes == 5L * cap - 16 && over.OutputUsed == 0, "Failed append charge");

var status = Runner(Raw(observe: true), "Raw.Make");
Check((int)status.Run([3, almost, 9]) == 5 && (int)status.RunChecked([3, almost, 9]) == 5 &&
    (int)status.RunChecked([2, almost, 9]) == 0, "Failure must originate at the append");
Reject<CheckedWorkLimitException>(() => status.RunChecked([3, almost, 9], default, null, Budget(cap)));
Reject<IterationLimitException>(() => status.Run([3, almost, 9], default, new(1)));

// Observers request the ordinary execution path. Every refusal must leave
// the same prefix debited there as in the unobserved execution.
object[] input = [3, Empty("int"), 7];
var observed = new IterationOptions(observe: _ => { });
foreach (var limit in new long[] { 0, 43, 44, 91, 92, 139, 140, 191, 192, 243, 244, 299 })
{
    var a = Budget(limit);
    var b = Budget(limit);
    var fastError = Reject<CheckedWorkLimitException>(() => raw.RunChecked(input, default, null, a));
    var slowError = Reject<CheckedWorkLimitException>(() => raw.RunChecked(input, default, observed, b));
    Check(fastError.Resource == "data byte" && slowError.Resource == fastError.Resource &&
        a.Used == b.Used && a.DataPeak == b.DataPeak && a.OutputUsed == 0, "Checkpoint mismatch");
}
var exact = Budget(data: 300, slots: 25, visits: 3, output: 56);
Check(((byte[])raw.RunChecked(input, default, null, exact)).Length == 56 &&
    exact.Used == new CheckedWork(25, 3, 300) && exact.OutputUsed == 56, "Exact budget");
foreach (var meter in new[] { Budget(slots: 24), Budget(visits: 2), Budget(output: 55) })
    Reject<CheckedWorkLimitException>(() => raw.RunChecked(input, default, null, meter));
Reject<IterationLimitException>(() => raw.Run(input, default, new(2)));
Reject<IterationLimitException>(() => raw.RunChecked(input, default, new(2)));
using (var cancelled = new CancellationTokenSource())
{
    var watch = new IterationOptions(observe: e =>
    {
        if (e.Phase == IterationPhase.Visit && e.Visits == 2) cancelled.Cancel();
    });
    var partial = Budget();
    Reject<OperationCanceledException>(() => raw.RunChecked(input, cancelled.Token, watch, partial));
    Check(partial.Used.DataBytes == 92 && partial.OutputUsed == 0, "Cancellation published a partial result");
    Reject<OperationCanceledException>(() => raw.Run(input, cancelled.Token));
}
Check(((byte[])raw.Run(input)).Length == 56, "Cancelled invocation contaminated retry");
var parallel = Enumerable.Range(1, 8).Select(i => Task.Run(() => (byte[])(i % 2 == 0
    ? raw.Run([17, input[1], i]) : raw.RunChecked([17, input[1], i])))).ToArray();
Task.WaitAll(parallel);
for (int i = 0; i < parallel.Length; i++)
    Check((int)Get("int", parallel[i].Result, 16) == i + 1, "Shared invocation storage");

// White-box storage control, isolated from the runner API. Exercise the
// private buffer used by the real retained Give step above. Inspect only
// capacities, and prove suppression before any visit can see a private value.
if (!System.Diagnostics.Debugger.IsAttached)
{
    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    var start = typeof(EntryRunner).GetMethod("StartColumn", hidden)!;
    var sessionType = start.GetParameters()[2].ParameterType;
    var plan = package.Analyze("Probe.Make").Dependencies.Single().Plan;
    var operation = plan.Steps.Single(s => s.Activity.Name == "ColumnAppend.int").Activity;
    var seed = Empty("int");
    using var token = new CancellationTokenSource();
    object Start(object session) => start.Invoke(make, [plan, seed, session])!;
    object Session(IterationOptions? options = null) => Activator.CreateInstance(sessionType, token.Token, options)!;
    var recording = Session();
    sessionType.GetProperty("IsRecording", hidden)!.SetValue(recording, true);
    Check(ReferenceEquals(Start(recording), seed) && ReferenceEquals(Start(Session(observed)), seed),
        "Recording or observer admitted a private value");
    var session = Session();
    var column = Start(session);
    var type = column.GetType();
    var append = type.GetMethod("Append", hidden)!;
    var finish = type.GetMethod("Finish", hidden)!;
    var data = type.GetField("data", hidden)!;
    int Capacity() => ((Array)data.GetValue(column)!).Length;
    var growth = new List<int>();
    for (int i = 0; i < 512; i++)
    {
        append.Invoke(column, [operation, i + 3, session]);
        if (growth.Count == 0 || growth[^1] != Capacity()) growth.Add(Capacity());
    }
    Check(growth.SequenceEqual([48, 96, 192, 384, 768, 1536, 3072]) && growth.Sum() == 6096, "Growth bound");
    token.Cancel();
    var interrupted = Reject<TargetInvocationException>(() => append.Invoke(column, [operation, 999, session]));
    Check(interrupted.InnerException is OperationCanceledException && Capacity() == 3072, "Builder cancellation");
    var finished = (byte[])finish.Invoke(column, null)!;
    Check(finished.Length == 2092 && (int)Get("int", finished, 511) == 514 && Count("int", seed) == 0,
        "Final trim, cancellation or seed isolation");
}
// Give does not expose raw column arguments. Retained plans supply malformed
// seeds, bad later positions, and an independently mutated host result.
void Replacements()
{
    var model = Raw(set: true);
    var replace = Runner(model, "Raw.Make");
    Check(Eligible(replace) && Eligible(Runner(Raw("uint", set: true), "Raw.Make")) &&
        !Eligible(Runner(Raw(set: true, extraUse: true, previous: model), "Raw.Make")), "Replacement eligibility");

    var seed = Append("int", Append("int", Append("int", Empty("int"), 1), 2), 3);
    var expected = Set("int", Set("int", seed, 0, -4), 1, -4);
    var snapshot = seed.ToArray();
    object[] pair = [2, seed, -4];
    var output = (byte[])replace.RunChecked(pair);
    Check(output.SequenceEqual(expected) && expected.SequenceEqual((byte[])replace.Run(pair)), "Replacement bytes");
    Array.Clear(output);
    Check(seed.SequenceEqual(snapshot) && expected.SequenceEqual((byte[])replace.RunChecked(pair)), "Escaped array");
    var bad = seed[..^1];
    Check(bad.SequenceEqual((byte[])replace.Run([0, bad, 0])) &&
        bad.SequenceEqual((byte[])replace.RunChecked([-1, bad, 0])), "Validated unvisited seed");
    Reject<InvalidDataException>(() => replace.RunChecked([1, bad, 0]));
    Reject<InvalidDataException>(() => replace.Run([1, Empty("uint"), 0]));
    var faulting = Runner(Raw(set: true, failItem: true), "Raw.Make");
    Reject<DivideByZeroException>(() => faulting.Run([1, bad, 1]));
    Reject<DivideByZeroException>(() => faulting.RunChecked([1, bad, 1]));
    Reject<ArgumentOutOfRangeException>(() => replace.Run([1, Empty("int"), 0]));
    var large = new byte[TextConstants.MaxBodyBytes];
    Empty("int").CopyTo(large, 0);
    BinaryPrimitives.WriteInt32LittleEndian(large.AsSpan(40), ColumnOperation.Capacity("int"));
    var boundary = (byte[])replace.Run([2, large, int.MinValue]);
    Check(boundary.Length == large.Length && (int)Get("int", boundary, 1) == int.MinValue &&
        (int)Get("int", large, 1) == 0, "Full-length replacement");
    var late = Budget();
    Reject<ArgumentOutOfRangeException>(() => replace.RunChecked([4, seed, 91], default, null, late));
    Check(late.Used == new CheckedWork(32, 4, 7 * 56) && late.OutputUsed == 0 &&
        seed.SequenceEqual(snapshot), "Late bounds or partial publication");
    var status = Runner(Raw(set: true, observe: true), "Raw.Make");
    Check((int)status.Run([4, seed, 91]) == 3 && (int)status.RunChecked([1, bad, 91]) == 5, "Fault origin");
    Reject<CheckedWorkLimitException>(() => status.RunChecked([4, seed, 91], default, null, Budget(data: 391)));

    // One complete scan and one result debit per successful write.
    for (int debit = 1; debit <= 4; debit++)
    {
        var limit = debit * seed.Length - 1;
        var first = Budget(data: limit);
        var reference = Budget(data: limit);
        Reject<CheckedWorkLimitException>(() => replace.RunChecked(pair, default, null, first));
        Reject<CheckedWorkLimitException>(() => replace.RunChecked(pair, default, observed, reference));
        Check(first.Used == reference.Used && first.Used.DataBytes == (debit - 1) * 56 &&
            first.DataPeak == reference.DataPeak && first.OutputUsed == 0 && seed.SequenceEqual(snapshot),
            "Replacement refusal altered a snapshot or charge");
    }
    var exact = Budget(data: 224, visits: 2, slots: 18, output: 56);
    Check(expected.SequenceEqual((byte[])replace.RunChecked(pair, default, null, exact)) &&
        exact.Used == new CheckedWork(18, 2, 224) && exact.OutputUsed == 56, "Replacement budget");
    Reject<CheckedWorkLimitException>(() => replace.RunChecked(pair, default, null, Budget(output: 55)));
    Reject<IterationLimitException>(() => replace.Run(pair, default, new(1)));

    // A grouped operation would require an ordered resource and cannot be a
    // private column update. Existing plan admission rejects this metadata.
    var step = model.Definitions.Single(d => d.Name == "Raw.Step").Plan;
    Reject<InvalidDataException>(() => Plan.Create([.. step.Steps.Select(s =>
        s.Activity.Name == "ColumnSet.int" ? s.Activity with { Groups = ["ledger"] } : s.Activity)], step.Result));
    if (System.Diagnostics.Debugger.IsAttached) return;
    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    var start = typeof(EntryRunner).GetMethod("StartColumn", hidden)!;
    var sessionType = start.GetParameters()[2].ParameterType;
    var session = Activator.CreateInstance(sessionType, CancellationToken.None, null)!;
    var state = start.Invoke(replace, [step, seed, session])!;
    var operation = step.Steps.Single(s => s.Activity.Name == "ColumnSet.int").Activity;
    var update = state.GetType().GetMethod("Update", hidden)!;
    var storage = state.GetType().GetField("data", hidden)!;
    update.Invoke(state, [operation, 0, -4, session]);
    var detached = storage.GetValue(state);
    update.Invoke(state, [operation, 1, -4, session]);
    var rejected = Reject<TargetInvocationException>(() => update.Invoke(state, [operation, -1, 5, session]));
    Check(rejected.InnerException is ArgumentOutOfRangeException, "Negative index accepted");
    Check(!ReferenceEquals(detached, seed) && ReferenceEquals(detached, storage.GetValue(state)) &&
        seed.SequenceEqual(snapshot), "Expected exactly one detached replacement buffer");
}
Replacements();

SnapshotChecks.Run();
CompiledColumnChecks.Run();
LoopWindowChecks.Run();
FirstInputChecks.Run();
ConditionalWindowChecks.Run();
GrowthChecks.Run().GetAwaiter().GetResult();
RetentionChecks.Run().GetAwaiter().GetResult();
checks += ApplicationChecks.Run();
checks += ReplacementChecks.Run();
checks += HelperTransferChecks.Run();
checks += HelperReplacementChecks.Run();
checks += IntegralTransferChecks.Run();
checks += FlagTransferChecks.Run();
checks += CharTransferChecks.Run();
checks += ConditionalTransferChecks.Run();
checks += GuardedArrayChecks.Run();
checks += GuardedTypedArrayChecks.Run();
checks += GuardedReplacementChecks.Run();
Console.WriteLine($"PASS {checks} linear column checks");
