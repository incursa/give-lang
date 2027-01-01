// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using FrozenModel;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    checks++;
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static Activity Arg(int id, string type) => new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
static Activity Const(int id, int value, string type = "int") => new(id, Form.Constant, "Const", type, [], [], [], Literal: value);
static Activity Op(int id, string op, string type, params int[] ids) => new(id, Form.Apply, op, type, [.. ids], [], []);

// Both fields point at a single child activity. Require is inside the child,
// so a partial evaluator that omits completion could miss a failing validator.
static EntryPackage Pair(string unit, int predicate)
{
    string child = $"record.Row.data.bytes.notes.lines@unit.{unit}";
    string pair = $"record.Pair.left.(Row.data.bytes.notes.lines).right.(Row.data.bytes.notes.lines)@unit.{unit}";
    var plan = Plan.Create([
        Arg(1, "bytes"), Arg(2, "lines"), Const(3, predicate),
        Op(4, "Require", "lines", 3, 2), Op(5, "Record", child, 1, 4),
        Op(6, "Record", pair, 5, 5)
    ], 6);
    string entry = unit + ".Build";
    return new([new(entry, plan)], [entry], null, null, [new(entry, ["bytes", "lines"], pair)]);
}

var direct = Pair("Local", 1);
var package = EntryPackage.Read(direct.Write());
byte[] data = [0, 255];
string[] notes = ["alpha", "β"];
var local = FrozenRecord.Capture(package, "Local.Build", data, notes);
var repeated = FrozenRecord.Capture(direct, "Local.Build", data, notes);
Check(local.TypeId.SequenceEqual(repeated.TypeId) && local.Digest.SequenceEqual(repeated.Digest),
    "Direct and package-reader versions disagree");
var payload = local.Write();
var restored = FrozenRecord.Read(package, "Local.Build", payload, local.TypeId, local.Digest);
data[1] = payload[0] = local.Digest[0] = local.TypeId[0] = 12;
notes[0] = "changed";
var pair = restored.Materialize();
PublishedRecord Child(PublishedRecord parent, string field) => (PublishedRecord)parent.Fields[field];
bool Intact(PublishedRecord row) => row.Fields["data"] is byte[] a && a is [0, 255] &&
    row.Fields["notes"] is string[] lines && lines is ["alpha", "β"];
var left = Child(pair, "left");
Check(Intact(left), "Caller arrays leaked");
((byte[])left.Fields["data"])[0] = 10;
((string[])left.Fields["notes"])[1] = "";
Check(Intact(Child(pair, "right")) && Intact(Child(restored.Materialize(), "left")) &&
    restored.Write().SequenceEqual(local.Write()) && restored.Digest.SequenceEqual(local.Digest) &&
    restored.TypeId.SequenceEqual(local.TypeId), "Aliased output or storage");
Reject<InvalidDataException>(() => FrozenRecord.Read(Pair("Other", 1), "Other.Build",
    local.Write(), local.TypeId, local.Digest));
var stricter = EntryPackage.Read(Pair("Local", 0).Write());
Check(stricter.Analyze("Local.Build").Output == local.Port, "Expected identical port text");
Reject<InvalidDataException>(() => FrozenRecord.Read(stricter, "Local.Build", local.Write(), local.TypeId, local.Digest));
Reject<ContractException>(() => FrozenRecord.Capture(stricter, "Local.Build", data, notes));
Reject<InvalidDataException>(() => FrozenRecord.Capture(package, "Local.Build", data.AsMemory(), notes));
Reject<InvalidDataException>(() => EntryPackage.Read(Encoding.UTF8.GetBytes(
    Encoding.UTF8.GetString(package.Write()).Replace("data.bytes", "data.view"))));

const string layout = "record.Sample.id.int.info.(Detail.a.sbyte.b.byte.c.short.d.ushort.e.uint.f.ulong.g.long.h.char.i.bit.j.bool.k.text.l.bytes.m.lines)";
const string module = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
static ScalarComposition Parts(string? pin, int predicate = 1, string descriptor = layout)
{
    var build = new ScalarPlan(Plan.Create([
        Arg(1, "lines"), Const(2, -1), Const(3, -128, "sbyte"), Const(4, 255, "byte"),
        Const(5, -32768, "short"), Const(6, 65535, "ushort"), Const(7, 0, "uint"),
        Op(8, "BitNot", "uint", 7), Op(9, "ConstU64", "ulong", 2, 2),
        Op(10, "CastChecked", "long", 2), Const(11, 0x1F98B, "char"), Const(12, 1, "bit"),
        Op(13, "Same", "bool", 2, 2),
        new Activity(14, Form.Constant, "Text", "text", [], [], []) { Text = "hello" },
        new Activity(15, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new([0, 255]) },
        Op(16, "PublishRecord", descriptor, 2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 1)
    ], 16));
    var first = new ScalarPlan(Plan.Create([
        Arg(1, descriptor), Op(2, "Field.0", "int", 1), Const(3, predicate), Op(4, "Require", "int", 3, 2)
    ], 4));
    return ScalarComposition.Create([
        new("Build", ScalarPlan.Read(Encoding.UTF8.GetBytes(build.Write())), null, pin),
        new("First", first, pin)
    ], [new("Build", ["Build"]), new("First", ["First"])]);
}

var app = ScalarComposition.Read(Encoding.UTF8.GetBytes(Parts(module).Write()));
var value = FrozenRecord.Capture(app, "Build", new string[] { "x" });
var bytes = value.Write();
var again = FrozenRecord.Read(app, "Build", bytes, value.TypeId, value.Digest);
Check(again.Write().SequenceEqual(bytes) && again.RunChecked(app, "First") is -1, "Checked consumption");
var fields = Child(again.Materialize(), "info").Fields;
Check(fields["a"] is (sbyte)-128 && fields["b"] is byte.MaxValue &&
    fields["c"] is short.MinValue && fields["d"] is ushort.MaxValue && fields["e"] is uint.MaxValue &&
    fields["f"] is ulong.MaxValue && fields["g"] is -1L && fields["h"] is Rune { Value: 0x1F98B } &&
    fields["i"] is Bit { Value: 1 } && fields["j"] is true && fields["k"] is "hello" &&
    fields["l"] is byte[] octets && octets is [0, 255] && fields["m"] is string[] lines && lines is ["x"],
    "Lost scalar domain");
var other = Parts(new string('b', 64));
var otherValue = FrozenRecord.Capture(other, "Build", new[] { "x" });
Check(otherValue.Digest.SequenceEqual(value.Digest) && !otherValue.TypeId.SequenceEqual(value.TypeId),
    "Payload and nominal identity must be separate");
Reject<InvalidDataException>(() => FrozenRecord.Read(other, "Build", bytes, value.TypeId, value.Digest));
Reject<InvalidDataException>(() => value.RunChecked(other, "First"));
var renamed = Parts(module, descriptor: layout.Replace("Detail.a.", "Detail.renamed."));
Reject<InvalidDataException>(() => FrozenRecord.Read(renamed, "Build", bytes, value.TypeId, value.Digest));
Reject<InvalidDataException>(() => value.RunChecked(renamed, "First"));
Reject<InvalidDataException>(() => ScalarComposition.Read(Encoding.UTF8.GetBytes(
    app.Write().Replace(module, module.ToUpperInvariant()))));
Reject<InvalidDataException>(() => FrozenRecord.Capture(Parts(null), "Build", new[] { "x" }));
Reject<InvalidDataException>(() => FrozenRecord.Capture(app, "Build", pair));
try { value.RunChecked(Parts(module, 0), "First"); throw new Exception("Consumer bypassed"); }
catch (CompositionException e) { Check(e.InnerException is ContractException, "Wrong consumer failure"); }

string json = Encoding.UTF8.GetString(bytes);
Check(Convert.ToHexString(value.TypeId) == "E52F7D9745AEBAF66CDE7BD90C7ED50D78F4336453A619907831FEF1D5202A0B",
    "Type formula or representation changed");
Check(Convert.ToHexString(value.Digest) == "AC5766A098421C3A443A3B778AD734A97D4ABD053000F1AC81FE4411DCDBAE88",
    "Scalar encoding changed");
Reject<InvalidDataException>(() => FrozenRecord.Read(app, "Build", bytes, value.TypeId[..31], value.Digest));
Reject<InvalidDataException>(() => FrozenRecord.Read(app, "Build", bytes, value.TypeId, new byte[32]));
Reject<InvalidDataException>(() => FrozenRecord.Read(app, "Build", new byte[FrozenRecord.MaxBytes + 1], value.TypeId, value.Digest));

// Use fresh digests for malformed data. Integrity alone cannot admit a value.
// Every field inside Detail is dormant for the consumer First.
void Bad(byte[] forged) => Reject<InvalidDataException>(() =>
    FrozenRecord.Read(app, "Build", forged, value.TypeId, SHA256.HashData(forged)));
void Mutate(string original, string replacement)
{
    if (!json.Contains(original, StringComparison.Ordinal)) throw new Exception("Missing test token " + original);
    Bad(Encoding.UTF8.GetBytes(json.Replace(original, replacement, StringComparison.Ordinal)));
}
Bad([]);
Bad([0xff]);
Bad(bytes[..^1]);
Bad([.. bytes, 32]);
Mutate("Detail", "Other");
Mutate("\"id\"", "\"Id\"");
Mutate("\"hello\"", "null");
Mutate("\"hello\"", "\"\\uD800\"");
Mutate("\"k\":\"hello\"", "\"k\":\"hello\",\"k\":\"hello\"");
Mutate("\"k\":\"hello\",", "");
Mutate("\"a\":\"-128\",\"b\":\"255\"", "\"b\":\"255\",\"a\":\"-128\"");
Mutate("\"-128\"", "\"-129\"");
Mutate("\"255\"", "\"0255\"");
Mutate("\"255\"", "255");
Mutate("18446744073709551615", "18446744073709551616");
Mutate("\"i\":\"1\"", "\"i\":\"2\"");
Mutate("\\uD83E\\uDD8B", "ab");
Mutate("true", "\"true\"");
Mutate("AP8=", "xxxx!");
Mutate("AP8=", "AP9="); // same bytes, nonzero unused bits
Mutate("hello", new string('x', Library.MaxUnits + 1));
Mutate("AP8=", Convert.ToBase64String(new byte[Library.MaxUnits + 1]));
Mutate("[\"x\"]", "[" + string.Concat(Enumerable.Repeat("\"\",", Library.MaxLines)) + "\"\"]");

// The deepest legal record can still contain a lines array.
string deep = "Leaf.items.lines";
for (int i = 1; i < RecordLayout.MaxDepth; i++) deep = $"N{i}.next.({deep})";
var nested = new ScalarPlan(Plan.Create([Arg(1, "lines"), Op(2, "PublishRecord", "record." + deep, 1)], 2));
var depth = ScalarComposition.Create([new("N", nested, null, module)], [new("N", ["N"])]);
var atLimit = FrozenRecord.Capture(depth, "N", new[] { "x" });
Check(FrozenRecord.Read(depth, "N", atLimit.Write(), atLimit.TypeId, atLimit.Digest)
    .Write().SequenceEqual(atLimit.Write()), "Depth boundary");
Reject<InvalidDataException>(() => RecordLayout.Parse("record.OneMore.next.(" + deep + ")"));
Console.WriteLine($"PASS {checks} frozen record checks");
Console.WriteLine($"type={Convert.ToHexString(value.TypeId)} payload={Convert.ToHexString(value.Digest)}");
