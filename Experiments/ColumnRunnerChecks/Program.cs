// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
    checks++;
}

void Refuse<T>(Action run) where T : Exception
{
    try { run(); }
    catch (T) { checks++; return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static Activity Arg(int slot, string type) => new(slot, Form.Argument, "Parameter", type, [], [], [], Literal: slot - 1);
static Activity Num(int slot, int n) => new(slot, Form.Constant, "Const", "int", [], [], [], Literal: n);
static Activity Bytes(int slot, byte[] data) =>
    new Activity(slot, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(data) };
static Activity Op(int slot, string name, string type, params int[] args) =>
    new(slot, Form.Apply, name, type, [.. args], [], []);
static Plan Body(params Activity[] ops) => Plan.Create([.. ops], ops.Length);
static CheckedWorkMeter Budget(long data) => new(new(5000, 100, data));
static ScalarPlan Scalar(Plan body, params NamedPlan[] steps) =>
    ScalarPlan.Read(Encoding.UTF8.GetBytes(new ScalarPlan(body, [.. steps]).Write()));
static EntryRunner Entry(Plan body, params NamedPlan[] steps)
{
    var package = EntryPackage.Read(new EntryPackage([new("Test.Run", body), .. steps], ["Test.Run"]).Write());
    return new(package.Link(["Test.Run"], [])["Test.Run"], (_, _) => throw new Exception("Unexpected host"));
}

static bool Equal(object a, object b) => (a, b) switch
{
    (byte[] x, byte[] y) => x.SequenceEqual(y),
    (string[] x, string[] y) => x.SequenceEqual(y),
    _ => a.Equals(b)
};

void All(Plan body, object input, object expected)
{
    var scalar = Scalar(body);
    var entry = Entry(body);
    var label = body.Steps[^1].Activity.Name;
    Check(scalar.UsesColumns && scalar.Proof.UsesDynamicChecks, label + " requires dynamic checks");
    Check(Equal(ScalarRunner.RunChecked(scalar, input), expected), "checked " + label);
    Check(Equal(ScalarRunner.Run(scalar, input), expected), "guided " + label);
    Check(Equal(entry.RunChecked([input]), expected), "checked entry " + label);
    Check(Equal(entry.Run([input]), expected), "prepared entry " + label);
}

(string Type, object Value, object Other)[] ports = [
    ("int", int.MinValue, 7), ("uint", uint.MaxValue, 1u),
    ("long", long.MinValue, 2L), ("ulong", ulong.MaxValue, 3UL),
    ("short", short.MinValue, (short)1), ("ushort", ushort.MaxValue, (ushort)1),
    ("sbyte", sbyte.MinValue, (sbyte)2), ("byte", byte.MaxValue, (byte)2),
    ("bit", new Bit(1), new Bit(0)), ("bool", true, false),
    ("char", new Rune(0x1f3b8), new Rune('Z')), ("text", "é\0🌈", ""),
    ("bytes", new byte[] { 0, 255 }, Array.Empty<byte>()),
    ("lines", new string[] { "one", "", "🧭" }, Array.Empty<string>())
];
foreach (var (type, value, other) in ports)
{
    byte[] empty = OwnedColumn.Empty(type);
    byte[] one = OwnedColumn.Append(type, empty, value);
    byte[] two = OwnedColumn.Append(type, one, other);
    All(Body(Arg(1, type), Bytes(2, empty), Op(3, "ColumnAppend." + type, "bytes", 2, 1)), value, one);
    All(Body(Arg(1, "bytes"), Op(2, "ColumnCount." + type, "int", 1)), two, 2);
    All(Body(Arg(1, "bytes"), Num(2, 0), Op(3, "ColumnGet." + type, type, 1, 2)), two, value);
    All(Body(Arg(1, type), Bytes(2, two), Num(3, 1), Op(4, "ColumnSet." + type, "bytes", 2, 3, 1)),
        value, OwnedColumn.Append(type, one, value));
}

var ints = OwnedColumn.Empty("int");
var valid = OwnedColumn.Append("int", ints, 37);
var bad = (byte[])valid.Clone();
bad[0] ^= 1;
var count = Body(Arg(1, "bytes"), Op(2, "ColumnCount.int", "int", 1));
var get = Body(Arg(1, "bytes"), Num(2, 0), Op(3, "ColumnGet.int", "int", 1, 2));
var fault = Body(Arg(1, "bytes"), Num(2, -1), Op(3, "ColumnGet.int", "int", 1, 2), Op(4, "FailureCode", "int", 3));
All(fault, valid, 3);
All(fault, bad, 5);
All(fault, OwnedColumn.Empty("uint"), 5);
var tooMany = (byte[])ints.Clone();
BinaryPrimitives.WriteInt32LittleEndian(tooMany.AsSpan(40), (1 << 20) + 1);
All(fault, tooMany, 5);
var setFault = Body(Arg(1, "bytes"), Num(2, 1), Op(3, "ColumnSet.int", "bytes", 1, 2, 2),
    Op(4, "FailureCode", "int", 3));
All(setFault, valid, 3);
All(setFault, bad, 5);
var recovered = Body(Arg(1, "bytes"), Num(2, 91), Op(3, "ColumnCount.int", "int", 1), Op(4, "Recover", "int", 3, 2));
All(recovered, bad, 91);
All(recovered, valid, 1);
Check(ScalarRunner.TryRun<int>(Scalar(get), ints) is ScalarResult<int>.Failure { Kind: ScalarFailure.Bounds }, "bounds");
Check(ScalarRunner.TryRun<int>(Scalar(count), bad) is ScalarResult<int>.Failure { Kind: ScalarFailure.InvalidValue }, "format");
Refuse<ArgumentOutOfRangeException>(() => Entry(get).Run([ints]));
Refuse<InvalidDataException>(() => Entry(count).RunChecked([bad]));

// A malformed later cell poisons even a count or a lookup of a valid prefix.
var corrupt = OwnedColumn.Append("text", OwnedColumn.Append("text", OwnedColumn.Empty("text"), "ok"), "x");
corrupt[^1] = 0xff;
All(Body(Arg(1, "bytes"), Op(2, "ColumnCount.text", "int", 1), Op(3, "FailureCode", "int", 2)), corrupt, 5);
All(Body(Arg(1, "bytes"), Num(2, 0), Op(3, "ColumnGet.text", "text", 1, 2),
    Op(4, "FailureCode", "int", 3)), corrupt, 5);
var lazy = Body(Arg(1, "int"), Bytes(2, bad), Op(3, "ColumnCount.int", "int", 2) with { Guards = [1] },
    Num(4, 7), new Activity(5, Form.Select, "Select", "int", [1, 3, 4], [], []));
All(lazy, 0, 7);
Check(Entry(lazy).RunChecked([0], default, null, Budget(0)).Equals(7), "dormant scan");
Refuse<InvalidDataException>(() => Entry(lazy).Run([1]));
var replay = ScalarRunner.Trace(Scalar(recovered), bad);
Check(replay.Failure == null && replay.Events.Single(e => e.Slot == 3) is
    { Phase: "fault", HandledBy: "Recover", Proven: false }, "handled trace");

// Budget limits are execution refusals. They must escape even through Recover.
void Exact(EntryRunner runner, object[] args, object result, long bytes)
{
    var meter = Budget(bytes);
    Check(Equal(runner.RunChecked(args, default, null, meter), result), "metered result");
    Check(meter.Used.DataBytes == bytes && meter.DataPeak == bytes, "unexpected debit");
    Refuse<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, Budget(bytes - 1)));
}

Exact(Entry(count), [valid], 1, valid.Length);
Exact(Entry(get), [valid], 37, valid.Length);
Exact(Entry(fault), [valid], 3, valid.Length);
Exact(Entry(recovered), [bad], 91, bad.Length);
var denied = Budget(bad.Length - 1);
Refuse<CheckedWorkLimitException>(() => Entry(recovered).RunChecked([bad], default, null, denied));
Check(denied.Used.DataBytes == 0, "partial scan debit");

var words = OwnedColumn.Empty("text");
var word = OwnedColumn.Append("text", words, "é🌈");
var append = Entry(Body(Arg(1, "bytes"), Arg(2, "text"), Op(3, "ColumnAppend.text", "bytes", 1, 2)));
Exact(append, [words, "é🌈"], word, words.Length + 6 + word.Length); // three UTF-16 units
var read = Entry(Body(Arg(1, "bytes"), Num(2, 0), Op(3, "ColumnGet.text", "text", 1, 2)));
Exact(read, [word], "é🌈", word.Length + 6); // six UTF-8 bytes
var lines = new[] { "a", "🎸" };
var original = OwnedColumn.Append("lines", OwnedColumn.Empty("lines"), Array.Empty<string>());
var updated = OwnedColumn.Set("lines", original, 0, lines);
var set = Entry(Body(Arg(1, "bytes"), Arg(2, "lines"), Num(3, 0), Op(4, "ColumnSet.lines", "bytes", 1, 3, 2)));
Exact(set, [original, lines], updated, original.Length + 8 + 6 + updated.Length);
// The decoder charges one variable payload, plus the validated window.
// Output publication uses the separate output counter.
var getLines = Entry(Body(Arg(1, "bytes"), Num(2, 0), Op(3, "ColumnGet.lines", "lines", 1, 2)));
var payloadSize = 8 + 1 + 4;
Exact(getLines, [updated], lines, updated.Length + payloadSize);
var outMeter = new CheckedWorkMeter(new(3, 0, updated.Length + payloadSize), outputLimit: payloadSize - 1);
Refuse<CheckedWorkLimitException>(() => getLines.RunChecked([updated], default, null, outMeter));
Check(outMeter.Used.DataBytes == updated.Length + payloadSize && outMeter.OutputUsed == 0, "publication accounting");
var beforeOutput = Budget(original.Length + 8 + 6);
Refuse<CheckedWorkLimitException>(() => set.RunChecked([original, lines], default, null, beforeOutput));
Check(beforeOutput.Used.DataBytes == beforeOutput.Limit.DataBytes, "refused output was debited");
var twice = Body(Bytes(1, valid), Op(2, "ColumnCount.int", "int", 1), Op(3, "Add", "int", 2, 2));
Exact(Entry(twice), [], 2, valid.Length * 2); // one literal admission, one scan, two uses

// A valid maximum-size window can be read. Even one additional empty cell is too large.
var nearLimit = new byte[(1 << 20) - 48];
var full = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"), nearLimit);
Check(full.Length == 1 << 20, "window boundary");
All(Body(Arg(1, "bytes"), Op(2, "ColumnCount.bytes", "int", 1)), full, 1);
All(Body(Arg(1, "bytes"), Bytes(2, []), Op(3, "ColumnAppend.bytes", "bytes", 1, 2),
    Op(4, "FailureCode", "int", 3)), full, 5);

var payload = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"), new byte[] { 5, 6 });
var appendBytes = Entry(Body(Arg(1, "bytes"), Arg(2, "bytes"), Op(3, "ColumnAppend.bytes", "bytes", 1, 2)));
var emptyBytes = OwnedColumn.Empty("bytes");
Exact(appendBytes, [emptyBytes, new byte[] { 5, 6 }], payload, emptyBytes.Length + 2 + payload.Length);
var detached = Body(Bytes(1, payload), Num(2, 0), Op(3, "ColumnGet.bytes", "bytes", 1, 2));
var run = Entry(detached);
var scalarCopy = Scalar(detached);
foreach (Func<object> invoke in new Func<object>[] {
    () => run.Run([]), () => run.RunChecked([]), () => ScalarRunner.Run(scalarCopy), () => ScalarRunner.RunChecked(scalarCopy)
})
{
    ((byte[])invoke())[0] = 0;
    Check(Equal(invoke(), new byte[] { 5, 6 }), "published data aliases a later invocation");
}

// Only the loop step contains a column operation. Two visits append indices 0 and 1.
var step = Body(Arg(1, "bytes"), Arg(2, "int"), Op(3, "ColumnAppend.int", "bytes", 1, 2),
    Num(4, 0), Op(5, "Truth", "bool", 4), Op(6, "IterationResult", "iteration.bytes", 5, 3));
Plan Loop(string name) => Body(Arg(1, "bytes"), Num(2, 2), Op(3, "Iterate." + name, "bytes", 2, 1));
var loop = Scalar(Loop("Step"), new NamedPlan("Step", step));
var iterated = Entry(Loop("Test.Step"), new NamedPlan("Test.Step", step));
var first = OwnedColumn.Append("int", ints, 0);
var last = OwnedColumn.Append("int", first, 1);
Check(loop.UsesColumns && !loop.Body.UsesColumns, "column use in step");
Check(Equal(ScalarRunner.Run(loop, ints), last) && Equal(ScalarRunner.RunChecked(loop, ints), last), "scalar step");
Check(Equal(iterated.Run([ints]), last), "prepared step");
Exact(iterated, [ints], last, ints.Length + first.Length * 2 + last.Length);
Refuse<IterationLimitException>(() => iterated.RunChecked([ints], default, new(1)));
Refuse<OperationCanceledException>(() => ScalarRunner.Run(loop, ints, new CancellationToken(true)));
using (var cancellation = new CancellationTokenSource())
{
    var cancel = new IterationOptions(observe: e =>
    {
        if (e.Phase == IterationPhase.Visit) cancellation.Cancel();
    });
    Refuse<OperationCanceledException>(() => ScalarRunner.RunChecked(loop, ints, cancellation.Token, cancel));
}
var blockStep = Body(Arg(1, "bytes"), Arg(2, "int"), Op(3, "ColumnAppend.int", "bytes", 1, 2),
    Num(4, 0), Op(5, "Truth", "bool", 4), Op(6, "BlockResult", "iteration.bytes", 5, 3));
var block = Scalar(Loop("Step"), new NamedPlan("Step", blockStep));
Check(block.UsesBlocks && Equal(ScalarRunner.RunChecked(block, ints), last) &&
    Equal(ScalarRunner.Run(block, ints), last), "block step");
var fold = Scalar(Body(Arg(1, "bytes"), Num(2, 2), Op(3, "Fold.Step", "bytes", 2, 1)),
    new NamedPlan("Step", Body(Arg(1, "bytes"), Arg(2, "int"), Op(3, "ColumnAppend.int", "bytes", 1, 2))));
Check(Equal(ScalarRunner.RunChecked(fold, ints), last) && Equal(ScalarRunner.Run(fold, ints), last), "fold step");

// A host or a qualified callee with a column-looking suffix remains an ordinary call.
const string host = "host.ColumnCount.int";
var ordered = Body(Arg(1, "bytes"), Op(2, "ColumnCount.int", "int", 1),
    Op(3, host, "int", 1) with { Effect = Effect.Ordered, Resource = "journal", After = [2] },
    Op(4, host, "int", 1) with { Effect = Effect.Ordered, Resource = "journal" });
var journal = new EntryPackage([new("Test.Write", ordered)], ["Test.Write"]);
var linked = journal.Link(["Test.Write"], [new(new(host, ["bytes"], "int", Effect.Ordered, "journal"), "scope")]);
int calls = 0;
var writer = new EntryRunner(linked["Test.Write"], (_, _) => ++calls);
Refuse<InvalidDataException>(() => writer.Run([bad]));
Refuse<InvalidDataException>(() => writer.RunChecked([bad]));
Check(calls == 0 && writer.RunChecked([valid]).Equals(2) && writer.Run([valid]).Equals(4), "ordered host gate");
var named = Entry(Body(Arg(1, "bytes"), Op(2, "call.ColumnCount.int", "int", 1)),
    new NamedPlan("ColumnCount.int", Body(Arg(1, "bytes"), Num(2, 42))));
Check(named.Run([bad]).Equals(42) && named.RunChecked([bad]).Equals(42), "qualified named call");

var composition = ScalarComposition.Create([new("Test.Part", Scalar(get))], [new("Test.Read", ["Test.Part"])]);
composition = ScalarComposition.Read(Encoding.UTF8.GetBytes(composition.Write()));
Check(composition.UsesColumns && CompositionRunner.Run(composition, "Test.Read", valid).Equals(37) &&
    CompositionRunner.RunChecked(composition, "Test.Read", valid).Equals(37), "composed read");
var observed = Body(Arg(1, "bytes"), Op(2, "scalar.Test.Read", "int", 1), Op(3, "FailureCode", "int", 2));
var package = new EntryPackage([new("Test.Code", observed)], ["Test.Code"], library: composition);
var restored = EntryPackage.Read(package.Write());
var wrapped = new EntryRunner(restored.Link(["Test.Code"], [])["Test.Code"], (_, _) => throw new Exception());
Check(restored.UsesColumns && wrapped.Run([bad]).Equals(5) && wrapped.RunChecked([ints]).Equals(3), "composed codes");
Console.WriteLine($"PASS {checks} column runner checks across {ports.Length} ports");
