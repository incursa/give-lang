// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Give.Computation;

int checks = 0;
void Check(bool valid, string label)
{
    if (!valid) throw new Exception(label);
    checks++;
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (InvalidDataException) { checks++; return; }
    throw new Exception("Accepted " + label);
}
static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
static Plan Raw(Activity a) => Plan.Create([a], 1);
static Activity Arg(int id, string port) => new(id, Form.Argument, "Parameter", port, [], [], [], Literal: id - 1);
static Activity Op(int id, string name, string port, params int[] args) =>
    new(id, Form.Apply, name, port, [.. args], [], []);
static Activity Data(int id, byte[] bytes) => new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };
static Activity Zero(int id) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: 0);
static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Bytes(text.ReplaceLineEndings("\n"))));
static EntryPackage Package(Plan plan) => new([new("Test.Read", plan)], ["Test.Read"]);

var previous = new StringBuilder();
foreach (var (label, wire) in LegacyDocuments.All())
{
    using var document = System.Text.Json.JsonDocument.Parse(wire);
    Check(document.RootElement.GetProperty("schema").GetString() == label, label);
    var input = Bytes(wire);
    var family = label.Split('.')[1];
    string restored = family switch
    {
        "computation" => PlanDocument.Write(PlanDocument.Read(input)),
        "scalar" => ScalarPlan.Read(input).Write(),
        "composition" => ScalarComposition.Read(input).Write(),
        "entries" => Encoding.UTF8.GetString(EntryPackage.Read(input).Write()),
        _ => throw new Exception("unknown fixture")
    };
    Check(restored == wire, "legacy round trip " + label);
    if (family == "computation")
        Check(PlanDocument.WriteGeneric(PlanDocument.ReadGeneric(input)) == wire, "generic " + label);
    previous.Append(wire).Append('\n');
}
Check(Hash(previous.ToString()) == "d560a36b8d570dcb79bf0a62117f9a8935702195376ebdba83f1648936308cab",
    "legacy labels changed");

// Pin the Give encoding of pre-column operations. A definition, call,
// host or part name cannot itself opt into a new wire profile.
var opaque = Raw(Data(1, "GIVECOL1"u8.ToArray()));
var line = Raw(new(1, Form.Constant, "Lines", "lines", [], [], []) { Bytes = LineConstants.Encode(["hi", ""]) });
var host = Plan.Create([Arg(1, "bytes"), Op(2, "host.ColumnCount.int", "int", 1)], 2);
var call = Plan.Create([Arg(1, "bytes"), Op(2, "call.ColumnCount.int", "bytes", 1)], 2);
var legacy = new EntryPackage([new("ColumnCount.int", Raw(Arg(1, "bytes"))), new("Test.Call", call),
    new("Test.Host", host)], ["Test.Call", "Test.Host"]);
var lib = ScalarComposition.Create([new("ColumnGet.text", new(line))], [new("Test.Data", ["ColumnGet.text"])]);
Check(!legacy.UsesColumns && !lib.UsesColumns && !opaque.UsesColumns, "misclassified user names or opaque bytes");
Check(Hash(PlanDocument.Write([new("ColumnGet.text", host)])) ==
    "6c3071e76d16cf0f0ce436bff164df2d1043e057e94aee592346c25e196a1926", "plan pin");
Check(Hash(new ScalarPlan(opaque).Write()) ==
    "4834faadd7d7c11672563b4cab8a5b2023cab3ec27143fc4625f4175a9d2f9b5", "opaque bytes pin");
Check(Hash(lib.Write()) ==
    "6937b8f023b34f65fbe0ddccb8311702fe3986d16d158040f443e8ccdc84592f", "composition pin");
Check(Hash(Encoding.UTF8.GetString(legacy.Write())) ==
    "5858fabf03b183ae556393afefa7aa99a215457977be291c1f47317945f9fa4a", "entry pin");
Check(legacy.Analyze("Test.Host").Requirements is [{ Name: "host.ColumnCount.int" }] &&
    legacy.Analyze("Test.Call").Dependencies is [{ Name: "ColumnCount.int" }], "lost binding");
Reject(() => legacy.Link(["Test.Host"], []), "missing host provider");

const string count = "ColumnCount.int";
var capability = MapPlan.Unary(count, "bytes", "int").Write();
Check(Hash(capability) == "96cb99229209b968d7b2610ac4bef45f65a027d6f733bbfd1972bd2d2310ffae" &&
    MapPlan.Read(Bytes(capability)).Operation?.Name == count, "ordinary map capability");

foreach (string port in new[] { "text", "bytes", "lines", "bool", "bit", "char", "sbyte", "byte",
    "short", "ushort", "int", "uint", "long", "ulong" })
{
    foreach (var (op, result, ids) in new (string, string, int[])[]
    {
        ("ColumnCount", "int", [1]), ("ColumnGet", port, [1, 2]),
        ("ColumnAppend", "bytes", [1, 3]), ("ColumnSet", "bytes", [1, 2, 3])
    })
    {
        string name = op + "." + port;
        string[] ports = ["bytes", "int", port];
        string[] argsIn = [.. ids.Select(i => ports[i - 1])];
        Check(ColumnOperation.TryParse(name, out var operation, out var type) && operation == op && type == port &&
            ColumnOperation.Valid(name, result, argsIn), name);
        Check(!ColumnOperation.Valid(name, "view", argsIn) && !ColumnOperation.Valid(name, result, argsIn[..^1]) &&
            !ColumnOperation.Valid(name, result, [.. argsIn, port]), "arity or result " + name);
        for (int i = 0; i < argsIn.Length; i++)
        {
            var wrong = argsIn.ToArray();
            wrong[i] = wrong[i] == "int" ? "uint" : "int";
            Check(!ColumnOperation.Valid(name, result, wrong), "operand " + name);
        }

        // Scalar assemblies accept a single projected argument, entries take three ports.
        var body = Plan.Create([Arg(1, $"record.Input.data.bytes.index.int.item.{port}"),
            Op(2, "Field.0", "bytes", 1), Op(3, "Field.1", "int", 1), Op(4, "Field.2", port, 1),
            Op(5, name, result, [.. ids.Select(i => i + 1)])], 5);
        var scalar = new ScalarPlan(body);
        string wire = scalar.Write();
        Check(body.UsesColumns && scalar.UsesColumns && scalar.Version == "give.scalar.v17" &&
            wire.Contains("give.computation.v6", StringComparison.Ordinal) &&
            ScalarPlan.Read(Bytes(wire)).Write() == wire && scalar.Proof.UsesDynamicChecks, "scalar " + name);
        var entry = Package(Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, port), Op(4, name, result, ids)], 4));
        byte[] encoded = entry.Write();
        Check(entry.UsesColumns && entry.Version == "give.entries.v15" &&
            EntryPackage.Read(encoded).Write().SequenceEqual(encoded), "entry " + name);
    }
}

foreach (string name in new[] { "ColumnCount", "columnCount.int", "ColumnCount.", "ColumnCount.Int",
    "ColumnCount.i32", "ColumnCount.view", "ColumnCount.string", "ColumnGet.int.more", "ColumnGet.int ",
    "ColumnCount.record.R.x.int", "ColumnClear.int", "host.ColumnCount.int", "call.ColumnCount.int" })
    Check(!ColumnOperation.TryParse(name, out _, out _), "unknown name " + name);

void RejectTyped(Plan p)
{
    Reject(() => new ScalarPlan(p), "invalid scalar operation");
    Reject(() => Package(p), "invalid entry operation");
}
foreach (var bad in new[] { Op(3, count, "int", 1, 2), Op(3, count, "int", 2),
    Op(3, count, "long", 1), Op(3, "ColumnGet.view", "int", 1, 2), Op(3, "ColumnAppend.char", "bytes", 1, 2),
    Op(3, "ColumnSet.uint", "bytes", 1, 2, 2), Op(3, count, "int", 1) with { Effect = Effect.Read },
    Op(3, count, "int", 1) with { Effect = Effect.Ordered, Resource = "store" } })
    RejectTyped(Plan.Create([Arg(1, "bytes"), Zero(2), bad], 2));
RejectTyped(Plan.Create([Arg(1, "bytes"), Zero(2), Op(3, "Slice", "view", 1, 2, 2), Op(4, count, "int", 3)], 4));

// A dormant, guarded use still needs a reader that understands its contract.
// Byte contents have no static meaning, including malformed transport headers.
var guarded = Plan.Create([Data(1, [0xff]), Zero(2), Op(3, count, "int", 1) with { Guards = [2] },
    Op(4, "Copy", "int", 2) with { After = [3] }], 4);
var mixed = PlanDocument.Write([new("Legacy", line), new("Guard", guarded)]);
var checkedMix = PlanDocument.Read(Bytes(mixed));
Check(checkedMix[1].Plan.UsesColumns && !checkedMix[0].Plan.UsesColumns &&
    PlanDocument.Write(checkedMix) == mixed, "mixed guard and order round trip");
var guardedPlan = new ScalarPlan(guarded);
Check(ScalarPlan.Read(Bytes(guardedPlan.Write())).UsesColumns, "guarded scalar");

foreach (var kind in new[] { "Fold", "IterationResult", "BlockResult" })
{
    var step = kind == "Fold"
        ? Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Op(3, "ColumnAppend.int", "bytes", 1, 2)], 3)
        : Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Op(3, "ColumnAppend.int", "bytes", 1, 2),
            Op(4, "Truth", "bool", 2), Op(5, kind, "iteration.bytes", 4, 3)], 5);
    string prefix = kind == "Fold" ? "Fold." : "Iterate.";
    var root = Plan.Create([Arg(1, "bytes"), Zero(2), Op(3, prefix + "Step", "bytes", 2, 1)], 1);
    var program = new ScalarPlan(root, [new("Step", step)]);
    Check(!root.UsesColumns && program.UsesColumns && program.Version == ScalarPlan.ColumnsSchema &&
        ScalarPlan.Read(Bytes(program.Write())).Functions["Step"].UsesColumns, "private " + kind);
    if (kind == "Fold") continue;
    var caller = Plan.Create([Arg(1, "bytes"), Zero(2), Op(3, prefix + "Test.Step", "bytes", 2, 1)], 1);
    var entry = new EntryPackage([new("Test.Loop", caller), new("Test.Step", step)], ["Test.Loop"]);
    Check(EntryPackage.Read(entry.Write()).UsesColumns, "entry step " + kind);
}

// The only new operation is inside a linked scalar part. Every enclosing
// package must carry its own capability, even when no entry invokes that part.
var direct = Plan.Create([Arg(1, "bytes"), Op(2, count, "int", 1)], 2);
// Identical spelling, arity and types, two explicit contracts. Neither
// reader falls back to the other after a failed version check.
string historical = PlanDocument.WriteGeneric([new("External", direct)]);
Check(Hash(historical) == "62036bd900f2671a4b2157dcdecd591ac1a7cc005c2322907ad49e2711106db2", "generic pin");
var generic = PlanDocument.ReadGeneric(Bytes(historical));
Check(!generic[0].Plan.UsesColumns && PlanDocument.WriteGeneric(generic) == historical, "generic round trip");
Reject(() => PlanDocument.Read(Bytes(historical)), "old label on a typed column");
Reject(() => PlanDocument.Write(generic), "implicit interpretation on write");
RejectTyped(generic[0].Plan);
var mapped = MapPlan.Read(Bytes(capability));
Check(!mapped.Item.UsesColumns && mapped.Write() == capability, "map capability round trip");
RejectTyped(mapped.Item);
string checkedPlan = PlanDocument.Write([new("External", direct)]);
Reject(() => PlanDocument.ReadGeneric(Bytes(checkedPlan)), "v6 in generic reader");
var mismatched = Plan.Create([Arg(1, "int"), Op(2, count, "int", 1)], 2);
Check(!mismatched.UsesColumns, "wrong signature must not retag a generic operation");
RejectTyped(mismatched);
var part = new ScalarPlan(direct);
var custom = Raw(Zero(1) with { Name = count });
Check(!custom.UsesColumns && PlanDocument.Read(Bytes(PlanDocument.Write([new("Custom", custom)])))
    [0].Plan.Steps[0].Activity.Name == count, "custom non-apply");
RejectTyped(custom);
var hostRead = Plan.Create([Arg(1, "bytes"), Op(2, count, "int", 1) with { Effect = Effect.Read }], 2);
Check(!hostRead.UsesColumns, "explicit effect became a pure column");
RejectTyped(hostRead);
foreach (string name in new[] { count, "ColumnGet.text", "ColumnAppend.bit", "ColumnSet.ulong" })
{
    var declaration = MapPlan.Unary(name, "bytes", "int", Effect.Read);
    var copy = MapPlan.Read(Bytes(declaration.Write()));
    Check(copy.Operation is { Effect: Effect.Read } op && op.Name == name && !copy.Item.UsesColumns, "user read");
}
var library = ScalarComposition.Create([new("Part", part)], [new("Lib.Count", ["Part"])]);
var callerBody = Plan.Create([Arg(1, "bytes"), Op(2, "scalar.Lib.Count", "int", 1)], 2);
var linked = new EntryPackage([new("Test.Link", callerBody)], ["Test.Link"], library: library);
var imported = EntryPackage.Read(linked.Write());
Check(library.UsesColumns && library.Version == "give.composition.v11" && imported.UsesColumns &&
    imported.OperationsVersion == EntryPackage.ColumnsSchema && !callerBody.UsesColumns &&
    imported.Library!.Parts["Part"].UsesColumns && imported.Write().SequenceEqual(linked.Write()), "library closure");
var inactive = new EntryPackage([new("Test.Old", opaque)], ["Test.Old"], library: library);
Check(EntryPackage.Read(inactive.Write()).UsesColumns, "inactive library");
var collision = ScalarComposition.Create([new(count, new(Raw(Arg(1, "bytes"))))], [new(count, [count])]);
var use = Plan.Create([Arg(1, "bytes"), Op(2, "scalar." + count, "bytes", 1)], 2);
var callerPackage = new EntryPackage([new("Test.Link", use)], ["Test.Link"], library: collision);
Check(!EntryPackage.Read(callerPackage.Write()).UsesColumns && callerPackage.Version == "give.entries.v2",
    "named scalar call");
var privateUse = new EntryPackage([new("Test.Old", opaque), new("Test.Hidden", direct)], ["Test.Old"]);
var removed = new EntryPackage([new("Test.Old", opaque)], ["Test.Old"], privateUse);
Check(privateUse.UsesColumns && !removed.UsesColumns && removed.Version == EntryPackage.BytesSchema, "snapshot refresh");
using (var memory = new MemoryStream())
{
    EntryCatalog.Write([privateUse], memory);
    memory.Position = 0;
    Check(EntryCatalog.Read(memory).Load("Test.Old").UsesColumns, "catalog");
}

void Mutate(string json, string from, string to, Action<byte[]> read)
{
    string replacement = json.Replace(from, to, StringComparison.Ordinal);
    Check(replacement != json, "missing mutation " + from);
    Reject(() => read(Bytes(replacement)), from + " as " + to);
}
string linkedJson = Encoding.UTF8.GetString(linked.Write());
foreach (var (current, prior) in new[] { ("give.entries.v15", "give.entries.v14"),
    ("give.composition.v11", "give.composition.v10"), ("give.scalar.v17", "give.scalar.v16"),
    ("give.computation.v6", "give.computation.v5"), (count, "ColumnCount.unknown"), (count, "ColumnGet.int") })
    Mutate(linkedJson, current, prior, b => EntryPackage.Read(b));
Mutate(mixed, "give.computation.v6", "give.computation.v5", b => PlanDocument.Read(b));
Mutate(mixed, "give.computation.v6", "other.computation.v6", b => PlanDocument.Read(b));
Mutate(historical, "give.computation.v1", "other.computation.v1", b => PlanDocument.ReadGeneric(b));
Mutate(capability, "give.map.v1", "other.map.v1", b => MapPlan.Read(b));
Mutate(lib.Write(), "give.composition.v10", "give.composition.v11", b => ScalarComposition.Read(b));
Mutate(new ScalarPlan(line).Write(), "give.scalar.v16", "give.scalar.v17", b => ScalarPlan.Read(b));
Mutate(Encoding.UTF8.GetString(Package(line).Write()), "give.entries.v14", "give.entries.v15", b => EntryPackage.Read(b));

const string output = "record.Answer.n.int@unit.Test";
var product = Plan.Create([Arg(1, "bytes"), Op(2, count, "int", 1), Op(3, "Record", output, 2)], 3);
var record = new EntryPackage([new("Test.Read", product)], ["Test.Read"], null, null,
    [new("Test.Read", ["bytes"], output)]);
Check(EntryPackage.Read(record.Write()).RecordResults["Test.Read"].Output == output, "record result contract");

// Neither a wide layout nor an older literal may mask a retained column operation.
string wide = "record.Metrics" + string.Concat(Enumerable.Range(0, 65).Select(i => $".a{i}.int")) + "@unit.Test";
var many = Plan.Create([Arg(1, "bytes"), Op(2, count, "int", 1),
    Op(3, "Record", wide, [.. Enumerable.Repeat(2, 65)])], 3);
var wideEntry = new EntryPackage([new("Test.Read", many)], ["Test.Read"], null, null,
    [new("Test.Read", ["bytes"], wide)]);
Check(EntryPackage.Read(wideEntry.Write()).Version == EntryPackage.ColumnsSchema, "wide column result");
var both = new EntryPackage([new("Test.Lines", line), new("Test.Count", direct)], ["Test.Lines"]);
Check(both.HasLineConstants && both.UsesColumns && both.OperationsVersion == EntryPackage.ColumnsSchema,
    "columns take precedence over lines");
Mutate(Encoding.UTF8.GetString(both.Write()), "give.entries.v15", "give.entries.v14", b => EntryPackage.Read(b));
var nonmatching = Plan.Create([Arg(1, "bytes"), Op(2, "ColumnCount.view", "int", 1)], 1);
Reject(() => new EntryPackage([new("Test.Lines", line), new("Test.Hidden", nonmatching)], ["Test.Lines"]),
    "unused ill-typed entry");
Mutate(library.Write(), "ColumnCount.int", "ColumnCount.view", b => ScalarComposition.Read(b));

// Existing literal limits apply before demand. v17 permits the base64 envelope
// above the old 1 MiB document cap, without changing the 1 MiB raw body cap.
const int mib = 1 << 20;
var full = Plan.Create([Data(1, new byte[mib]), Op(2, count, "int", 1)], 2);
var maximum = new ScalarPlan(full);
Check(ScalarPlan.Read(Bytes(maximum.Write())).ConstantBytes == mib, "inclusive literal bound");
Reject(() => Plan.Create([.. full.Steps.Select(s => s.Activity), Data(3, [1])], 2), "oversized aggregate");
var eight = Enumerable.Range(0, 8).Select(i => new NamedPlan("Test.Read" + i, full)).ToArray();
Check(new EntryPackage([.. eight], ["Test.Read0"]).ConstantBytes == 8 * mib, "package boundary");
Reject(() => new EntryPackage([.. eight, new("Test.Extra", opaque)], ["Test.Read0"]), "package overflow");
Console.WriteLine($"PASS {checks} column model checks");
