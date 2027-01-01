// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

int checks = 0;
void Check(bool condition, string why)
{
    if (!condition) throw new Exception(why);
    checks++;
}
void Reject<T>(Action invalid, string contains = "") where T : Exception
{
    try { invalid(); }
    catch (T e) when (e.Message.Contains(contains, StringComparison.Ordinal)) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name} {contains}");
}

static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static (FrozenTable Table, FrozenReference Expected) Store(Schema schema, params FrozenItem[] items)
{
    using var output = new MemoryStream();
    var index = FrozenCollection.Create(output, schema, items);
    var reference = index.ReferenceAt(0);
    output.Position = 0;
    var table = FrozenTable.Load(output, index.Pin, new());
    table.Index.ValidateBindings([reference]);
    return (table, reference);
}
static FrozenCollection RoundTrip(Schema schema, params FrozenItem[] items)
{
    var (table, reference) = Store(schema, items);
    return FrozenCollection.Open(table, 0, reference, schema);
}

// The outer frame, pin and slot reference are valid, even for hostile payloads.
static FrozenCollection Reframe(Schema schema, byte[] data)
{
    using var frame = new MemoryStream();
    FrozenBlob blob = new(data.Length + 2, Hash([42, .. data, 43]));
    var index = FrozenTable.Create(frame, [new(blob, schema.TypeId, 1, data.Length)],
        _ => new MemoryStream([42, .. data, 43]), new());
    frame.Position = 0;
    var table = FrozenTable.Load(frame, index.Pin, new());
    return FrozenCollection.Open(table, 0, index.ReferenceAt(0), schema);
}

static EntryPackage Prices(string owner, int minimum)
{
    string source = $$"""
        namespace {{owner}};
        public record Money { int cents; string currency; requires Valid; }
        private bool Valid(int cents, string currency) { return cents >= {{minimum}}; }
        public record Price { Money amount; bytes code; lines tags; }
        public Price Build(int cents) { return Price(Money(cents,"USD"),Utf8("A"),SplitLines("sale")); }
        """;
    var build = new GivePackage([new(source, "Prices.gv")], recordEntries: [owner + ".Build"]);
    return EntryPackage.Read(build.Model.Write());
}

var package = Prices("Pricing", 0);
var price = FrozenShape.Record(package, "Pricing.Build");
var money = price.Field("amount");
var code = new byte[] { 65 };
var tags = new[] { "sale" };
var row = price.Row(money.Row(375, "USD"), code, tags);
code[0] = 0;
tags[0] = "altered";
var prices = Schema.Array(price);
var (table, expected) = Store(prices, new(row), new(row));
var catalog = FrozenCollection.Open(table, 0, expected, prices);
var copy = (FrozenRow)catalog.At(0);
Check((int)((FrozenRow)copy["amount"])["cents"] == 375 &&
    (string)((FrozenRow)copy["amount"])["currency"] == "USD", "Nested price");
((byte[])copy["code"])[0] = 9;
((string[])copy["tags"])[0] = "replaced";
Check(((byte[])copy["code"])[0] == 65 && ((string[])copy["tags"])[0] == "sale", "Row alias");
Reject<ArgumentException>(() => _ = copy["Cents"]);
Reject<InvalidDataException>(() => price.Row(money.Row(1, "USD"), code));
Reject<InvalidDataException>(() => price.Row(money.Row(1, "USD"), tags, code));
Reject<InvalidDataException>(() => money.Row(1L, "USD"));
Reject<InvalidDataException>(() => FrozenShape.Scalar("view"));
Reject<InvalidDataException>(() => FrozenShape.Scalar(price.Port));
Reject<InvalidDataException>(() => FrozenShape.Record(package, "Pricing.Valid"));
foreach (var other in new[] { Prices("Other", 0), Prices("Pricing", 1) })
{
    var changed = FrozenShape.Record(other, other.Exports.Single());
    Check(changed.TypeId != price.TypeId, "Lost owner or validator identity");
    Reject<InvalidDataException>(() => FrozenCollection.Open(table, 0, expected, Schema.Array(changed)));
    Reject<InvalidDataException>(() => changed.Row(money.Row(1, "USD"), code, tags));
    Reject<InvalidDataException>(() => Store(Schema.Array(changed), new FrozenItem(row)));
}
Reject<InvalidDataException>(() => FrozenCollection.Open(table, 0, expected with { Id = new('0', 64) }, prices));
Reject<InvalidDataException>(() => FrozenCollection.Open(table, 0, expected, Schema.Set(price)));

// Data under a checked layout is still untrusted at a predicate boundary.
var raw = (FrozenRow)RoundTrip(prices, new FrozenItem(price.Row(money.Row(-1, "USD"), code, tags))).At(0);
var run = new EntryRunner(package.Link(package.Exports, [])["Pricing.Build"], (_, _) => throw new Exception());
var amount = (FrozenRow)raw["amount"];
Reject<ContractException>(() => run.RunChecked([amount["cents"]]));
Reject<ContractException>(() => run.Run([amount["cents"]]));
Reject<InvalidDataException>(() => Store(prices, new FrozenItem(run.RunChecked([375]))));
var pricePayload = table.Resolve(0, expected).ToArray();
Check(Reframe(prices, pricePayload).Count == 2, "Nonzero table offset");
Reject<InvalidDataException>(() => Reframe(prices, pricePayload[..^1]));
pricePayload[^1] = 0xff;
Reject<InvalidDataException>(() => Reframe(prices, pricePayload)); // final unrequested record, last line


// All scalar domains have distinct representations or distinct type identities.
var integer = FrozenShape.Scalar("int");
var text = FrozenShape.Scalar("text");
var octets = FrozenShape.Scalar("bytes");
var ids = new HashSet<string>();
foreach (var (port, value) in new (string, object)[] {
    ("int", int.MinValue), ("long", long.MinValue), ("uint", uint.MaxValue), ("ulong", ulong.MaxValue),
    ("short", short.MinValue), ("ushort", ushort.MaxValue), ("byte", byte.MaxValue), ("sbyte", sbyte.MinValue),
    ("bit", new Bit(1)), ("char", new Rune(0x10FFFF)), ("bool", true), ("text", "A\0🎁"),
    ("bytes", new byte[] { 0, 255 }), ("lines", new[] { "", "é", "a\nb" }) })
{
    var type = Schema.Set(FrozenShape.Scalar(port));
    var set = RoundTrip(type, new FrozenItem(value));
    Check(ids.Add(type.TypeId) && set.Contains(value) && set.Contains(set.KeyAt(0)) &&
        set.At(0).GetType() == value.GetType(), port);
    Reject<InvalidDataException>(() => Store(type, new(value), new(value)), "Duplicate");
}
var byCode = Schema.Map(octets, price);
FrozenItem[] pairs = [new(new byte[] { 255 }, row), new(new byte[] { 0 }, row)];
var forward = Store(byCode, pairs);
var reverse = Store(byCode, [.. pairs.Reverse()]);
Check(forward.Table.Index.Pin == reverse.Table.Index.Pin, "Map permutation");
var map = FrozenCollection.Open(forward.Table, 0, forward.Expected, byCode);
Check(((byte[])map.KeyAt(0))[0] == 0 && ((byte[])map.KeyAt(1))[0] == 255, "Unsigned byte ordering");
((byte[])pairs[1].Item)[0] = 9;
((byte[])map.KeyAt(0))[0] = 10;
Check(map.TryGet(new byte[] { 0 }, out var found) && found is FrozenRow &&
    !map.TryGet(new byte[] { 9 }, out var missing) && missing == null, "Key isolation or miss");
Reject<InvalidDataException>(() => map.Contains("0"));
Reject<InvalidDataException>(() => Store(byCode, new FrozenItem(code)));
Reject<InvalidDataException>(() => Store(prices, new FrozenItem(row, row)));
Reject<InvalidDataException>(() => Store(byCode, new(code, row), new(code.ToArray(), raw)), "Duplicate");
var coupons = Schema.Map(money, integer);
Check(RoundTrip(coupons, new FrozenItem(money.Row(375, "USD"), 7))
    .TryGet(money.Row(375, "USD"), out var saved) && saved is 7, "Record key lookup");
Reject<InvalidDataException>(() => Store(coupons, new(money.Row(375, "USD"), 1), new(money.Row(375, "USD"), 2)));
var unique = Schema.Set(text);
FrozenItem[] words = [new("aa"), new("z"), new(""), new("a"), new("b")];
var unsorted = Store(unique, words);
Check(unsorted.Table.Index.Pin == Store(unique, [.. words.Reverse()]).Table.Index.Pin, "Set permutation");
var ordered = FrozenCollection.Open(unsorted.Table, 0, unsorted.Expected, unique);
Check(Enumerable.Range(0, ordered.Count).Select(i => (string)ordered.KeyAt(i))
    .SequenceEqual(["", "a", "b", "z", "aa"]), "Encoded key order");
Check(words.All(w => ordered.Contains(w.Item)) && !ordered.Contains("absent"), "Binary search");
Check(RoundTrip(unique, new("é"), new("e\u0301")).Count == 2, "Unexpected normalization");
Reject<InvalidDataException>(() => Store(unique, new FrozenItem("\ud800")));
Reject<InvalidDataException>(() => Store(unique, new FrozenItem(new string('a', (1 << 20) + 1))));
Reject<InvalidDataException>(() => Store(Schema.Set(octets), new FrozenItem(new sbyte[] { -1 })));
Check(RoundTrip(unique).Count == 0 && RoundTrip(byCode).Count == 0 && RoundTrip(prices).Count == 0, "Empty");
Reject<ArgumentOutOfRangeException>(() => map.At(-1));
Reject<ArgumentOutOfRangeException>(() => map.KeyAt(2));
Reject<InvalidOperationException>(() => catalog.Contains(row));
Reject<InvalidOperationException>(() => catalog.KeyAt(0));

// Independent payloads with complete outer-table pins. Prefix counts, field
// widths, duplicate keys and ordering must all be checked before the first read.
static byte[] Payload(Schema schema, int count, params byte[] contents)
{
    byte[] data = [.. "GIVECOL1"u8, .. Convert.FromHexString(schema.TypeId), 0, 0, 0, 0, .. contents];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), count);
    return data;
}
void Invalid(Schema schema, int count, params byte[] contents) =>
    Reject<InvalidDataException>(() => Reframe(schema, Payload(schema, count, contents)));
var keys = Schema.Set(FrozenShape.Scalar("byte"));
Invalid(Schema.Array(FrozenShape.Scalar("byte")), (1 << 20) + 1, new byte[(1 << 20) + 1]);
Invalid(keys, -1);
Invalid(keys, int.MaxValue);
Invalid(keys, 0, 0);
Invalid(keys, 2, 4, 4);
Invalid(keys, 2, 4, 3);
Invalid(Schema.Array(FrozenShape.Scalar("bit")), 2, 0, 2);
Invalid(Schema.Array(FrozenShape.Scalar("char")), 1, 0, 216, 0, 0);
Invalid(Schema.Array(FrozenShape.Scalar("lines")), 1, 4, 0, 0, 0, 1, 0, 0, 0);
Invalid(unique, 1, 2, 0, 0, 0, 192, 128);
Invalid(unique, 1, 255, 255, 255, 255);
var flags = Schema.Map(FrozenShape.Scalar("byte"), FrozenShape.Scalar("bool"));
Invalid(flags, 2, 1, 1, 1, 0);
Invalid(flags, 2, 1, 1, 2, 2);
Invalid(flags, 2, 1, 1, 2);
var valid = Payload(flags, 2, 1, 1, 2, 0);
Check(Reframe(flags, valid).TryGet((byte)2, out var flag) && flag is false, "Independent map");
for (int end = 0; end < valid.Length; end++)
    Reject<InvalidDataException>(() => Reframe(flags, valid[..end]));
Reject<InvalidDataException>(() => Reframe(keys, valid));
valid[0] ^= 1;
Reject<InvalidDataException>(() => Reframe(flags, valid));

// A single collection can exceed the scalar byte limit without widening it.
using var stream = new MemoryStream();
const int count = 600_000;
var numbers = Schema.Array(integer);
var entries = Enumerable.Range(0, count).Select(i => new FrozenItem(i - 123));
var index = FrozenCollection.Create(stream, numbers, entries);
stream.Position = 0;
var resident = FrozenTable.Load(stream, index.Pin, new());
var reference = index.ReferenceAt(0);
var values = FrozenCollection.Open(resident, 0, reference, numbers);
// Independent vector from SHA-256 and little-endian fixed-width encodings.
Check(numbers.TypeId == "473f8a4be87595acac3717815602dd82b2a16c33ee46ff814a2700725ed15252" &&
    index.Pin == "434b394afd142286adbd84f1aab844fac43d52b52c88f6b764f5180b22b918f1", "Identity vector");
Check(index.StoredBytes == 44 + count * 4 && values.Count == count, "Multi-MiB frame");
stream.GetBuffer().AsSpan().Clear();
foreach (int i in new[] { 0, 1, 123, 4095, 65536, count - 1 })
    Check((int)values.At(i) == i - 123, "Large array isolation");
Reject<FrozenTableLimitException>(() => FrozenCollection.Open(resident, 0, reference, numbers, new(Count: count - 1)));
Reject<FrozenTableLimitException>(() => FrozenCollection.Open(resident, 0, reference, numbers, new(Bytes: 100)));
Reject<FrozenTableLimitException>(() => FrozenCollection.Create(Stream.Null, numbers, entries, new(Count: 1)));
Reject<FrozenTableLimitException>(() => FrozenCollection.Create(Stream.Null, numbers, entries, new(Bytes: 47)));
Reject<FrozenTableLimitException>(() => FrozenCollection.Create(Stream.Null, numbers, entries,
    tableLimits: new(BuildBytes: 47)));
Reject<ArgumentOutOfRangeException>(() => FrozenCollection.Open(resident, 0, reference, numbers, new(-1)));

using var stop = new CancellationTokenSource();
IEnumerable<FrozenItem> Interrupt()
{
    yield return new(2);
    stop.Cancel();
    yield return new(1);
    throw new Exception("Continued after cancellation");
}
using var partial = new MemoryStream();
Reject<OperationCanceledException>(() => FrozenCollection.Create(partial, Schema.Set(integer), Interrupt(), token: stop.Token));
Check(partial.Length == 0, "Published interrupted encoding");
Reject<OperationCanceledException>(() => FrozenCollection.Open(resident, 0, reference, numbers, token: stop.Token));
Reject<OperationCanceledException>(() => FrozenCollection.Create(Stream.Null, numbers, entries, token: stop.Token));
Console.WriteLine($"PASS {checks} frozen collection checks, {count} int values, {index.StoredBytes} stored bytes");
Console.WriteLine($"int-array type {numbers.TypeId}, table {index.Pin}");
QueryChecks.Test(price, row);
Console.WriteLine($"PASS {SourceChecks.Run()} source and query publication checks");
Console.WriteLine($"PASS {SourceAdversary.Run()} frozen source adversarial checks");
Console.WriteLine($"PASS {ProduceChecks.Run()} checked Give collection producers");
Console.WriteLine($"PASS {ProducerRunnerChecks.Run()} checked producers and nested rows");
Console.WriteLine($"PASS {AdmissionChecks.Run()} typed collection admission and call limits");
Console.WriteLine($"PASS {ManyChecks.Run()} multi-table build checks");
Console.WriteLine($"PASS {BoundaryChecks.Run()} collection boundary checks");
Console.WriteLine($"PASS {QueryRunnerChecks.Run()} typed query runner checks");
