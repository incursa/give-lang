// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Computation.Frozen;
using static Monad.Computation.Frozen.OwnedColumn;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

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
    throw new Exception($"Expected {typeof(T).Name}, check {checks + 1}");
}

// Inspect retention without adding public instrumentation or taking a mutable alias.
void Storage(FrozenCollection collection, FrozenBytes source, bool whole, bool fixedWidth)
{
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    object? Field(string name) => typeof(FrozenCollection).GetField(name, flags)!.GetValue(collection);
    var data = (FrozenBytes)Field("data")!;
    Check(data.Count == source.Count && data.Equals(source) == whole, "Wrong backing identity");
    Check((bool)typeof(FrozenBytes).GetProperty("IsWhole", flags)!.GetValue(data)!, "Retained unrelated bytes");
    var rows = (Array?)Field("rows");
    Check(fixedWidth ? rows == null : rows?.Length == collection.Count, "Wrong index storage");
}

static FrozenTable Pack(Schema schema, byte[] window, bool whole)
{
    int offset = whole ? 0 : 7;
    byte[] data = whole ? window : [.. new byte[offset], .. window, .. new byte[65536]];
    FrozenBlob blob = new(data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
    using var frame = new MemoryStream();
    var index = FrozenTable.Create(frame, [new(blob, schema.TypeId, offset, window.Length)],
        _ => new MemoryStream(data, false), new());
    frame.Position = 0;
    return FrozenTable.Load(frame, index.Pin, new());
}

var number = FrozenShape.Scalar("int");
var boolean = FrozenShape.Scalar("bool");
var bytes = FrozenShape.Scalar("bytes");
var ints = Schema.Array(number);
var flags = Schema.Array(boolean);
var pages = Schema.Array(bytes);
var aliases = new FrozenSource(ints, 4096, Enumerable.Range(0, 4096).Select(i => new FrozenItem(i)));
using (var frame = new MemoryStream())
{
    var index = FrozenCollection.CreateMany(frame, [aliases, aliases]);
    Check(index.Pin == "2b416414e20544a377a98d3c139e04c28b9f88c37103029e4fb81dfef89e40ac" &&
        index.StoredBytes == 16428 && index.BlobCount == 1, "Original frame changed");
    frame.Position = 0;
    var table = FrozenTable.Load(frame, index.Pin, new());
    Array.Clear(frame.GetBuffer());
    for (int slot = 0; slot < 2; slot++)
    {
        var expected = index.ReferenceAt(slot);
        var source = table.Resolve(slot, expected);
        var collection = FrozenCollection.Open(table, slot, expected, ints);
        Storage(collection, source, true, true);
        Array.Clear(source.ToArray());
        Check((int)collection.At(0) == 0 && (int)collection.At(4095) == 4095, "Host changed stored value");
        Reject<ArgumentOutOfRangeException>(() => collection.At(-1));
        Reject<ArgumentOutOfRangeException>(() => collection.At(4096));
        Reject<FrozenTableLimitException>(() => FrozenCollection.Open(table, slot, expected, ints, new(Bytes: 16427)));
        Reject<OperationCanceledException>(() => FrozenCollection.Open(table, slot, expected, ints, token: new(true)));
    }
}

foreach (bool whole in new[] { true, false })
{
    var encoded = Append("bytes", Empty("bytes"), new byte[] { 3, 4 });
    var table = Pack(pages, encoded, whole);
    var expected = table.Index.ReferenceAt(0);
    var collection = FrozenCollection.Open(table, 0, expected, pages);
    Storage(collection, table.Resolve(0, expected), whole, false);
    ((byte[])collection.At(0))[0] = 22;
    Check((byte[])collection.At(0) is [3, 4], "Returned mutable array aliases storage");
    Reject<InvalidDataException>(() => FrozenCollection.Open(table, 0, expected, ints));
    var good = Append("bool", Append("bool", Empty("bool"), true), false);
    var valid = Pack(flags, good, whole);
    var key = valid.Index.ReferenceAt(0);
    Storage(FrozenCollection.Open(valid, 0, key, flags), valid.Resolve(0, key), whole, true);
    void Corrupt(Schema type, byte[] bad)
    {
        var repacked = Pack(type, bad, whole);
        var plan = Plan.Create([new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)], 1);
        var package = new EntryPackage([new("Reader.Run", plan)], ["Reader.Run"]);
        var query = FrozenQuery.Create(package, [type], repacked.Index);
        Reject<InvalidDataException>(() => query.Validate(repacked, query.Pin));
        Reject<InvalidDataException>(() => query.Open(repacked, query.Pin));
    }
    Corrupt(flags, [.. good[..^1], 2]);
    Corrupt(flags, [.. good, 0]);
    Corrupt(flags, good[..^1]);
    var text = Append("text", Empty("text"), "a");
    Corrupt(Schema.Array(FrozenShape.Scalar("text")), [.. text[..^1], 255]);
    var map = Schema.Map(number, boolean);
    using var output = new MemoryStream();
    var saved = FrozenCollection.Create(output, map, [new(1, true), new(256, false)]);
    output.Position = 0;
    var raw = FrozenTable.Load(output, saved.Pin, new()).Resolve(0, saved.ReferenceAt(0)).ToArray();
    var canonical = Pack(map, raw, whole);
    var reference = canonical.Index.ReferenceAt(0);
    var lookup = FrozenCollection.Open(canonical, 0, reference, map);
    Storage(lookup, canonical.Resolve(0, reference), whole, true);
    Check((int)lookup.KeyAt(0) == 256 && lookup.TryGet(256, out var value) && value is false &&
        lookup.TryGet(1, out value) && value is true && !lookup.Contains(3), "Map stride or encoded order");
    Reject<ArgumentOutOfRangeException>(() => lookup.KeyAt(int.MaxValue));
    Corrupt(map, [.. raw[..49], .. raw[44..49]]);
    Corrupt(map, [.. raw[..44], .. raw[49..], .. raw[44..49]]);
    Corrupt(map, [.. raw[..^1], 3]);
}

// A nested variable leaf must disable stride addressing for the entire row.
foreach (string port in new[] { "int", "bytes" })
{
    string result = $"record.Outer.point.(Point.x.{port})@unit.Data";
    var plan = Plan.Create([new(1, Form.Argument, "Parameter", port, [], [], [], Literal: 0),
        new(2, Form.Apply, "Record", $"record.Point.x.{port}@unit.Data", [1], [], []),
        new(3, Form.Apply, "Record", result, [2], [], [])], 3);
    var package = new EntryPackage([new("Data.Make", plan)], ["Data.Make"], null, null, [new("Data.Make", [port], result)]);
    var shape = FrozenShape.Record(package, "Data.Make");
    FrozenRow Row(object item) => shape.Row(shape.Field("point").Row(item));
    var schema = Schema.Array(shape);
    using var frame = new MemoryStream();
    var index = FrozenCollection.Create(frame, schema,
        [new(Row(port == "int" ? 1 : new byte[1])), new(Row(port == "int" ? 42 : new byte[17]))]);
    frame.Position = 0;
    var table = FrozenTable.Load(frame, index.Pin, new());
    var collection = FrozenCollection.Open(table, 0, index.ReferenceAt(0), schema);
    Storage(collection, table.Resolve(0, index.ReferenceAt(0)), true, port == "int");
    object leaf = ((FrozenRow)((FrozenRow)collection.At(1))["point"])["x"];
    Check(port == "int" ? leaf is 42 : leaf is byte[] { Length: 17 }, "Nested leaf");
}

// Cross multiple complete chunks and compare to the original single-source encoder.
foreach (int n in new[] { 0, 16373, 16374, 65536 })
{
    var source = new FrozenSource(ints, n, Enumerable.Range(0, n).Select(i => new FrozenItem(i)));
    var original = FrozenCollection.Create(Stream.Null, ints, source.Items);
    var description = FrozenCollection.CreateMany(Stream.Null, [source]);
    Check(original.Pin == description.Pin && description.StoredBytes == 44 + n * 4, "Chunk boundary changed pin");
}

int visits = 0;
IEnumerable<FrozenItem> Pages()
{
    byte[] block = new byte[FrozenTable.ChunkBytes];
    for (int i = 1; i <= 3; i++)
    {
        visits++;
        block[^1] = (byte)i;
        yield return new(block);
    }
}
var large = new FrozenSource(pages, 3, Pages());
var tags = new FrozenSource(Schema.Set(number), 2, [new(9), new(7)]);
const int size = 44 + 3 * (4 + FrozenTable.ChunkBytes);
var preview = FrozenCollection.CreateQueryTable(Stream.Null, [large, tags, large], new(Bytes: size));
Check(visits == 3 && preview.StoredBytes == size + 52, "Alias enumeration or length changed");
using (var frame = new MemoryStream())
{
    var written = FrozenCollection.CreateQueryTable(frame, [large, tags, large], new(Bytes: size));
    Check(visits == 6 && preview.Pin == written.Pin, "Stream.Null and writer disagree");
    frame.Position = 0;
    var table = FrozenTable.Load(frame, written.Pin, new());
    var saved = FrozenCollection.Open(table, 2, preview.ReferenceAt(2), pages);
    Check(((byte[])saved.At(0))[^1] == 1 && ((byte[])saved.At(2))[^1] == 3, "Producer array retained");
    var set = FrozenCollection.Open(table, 1, preview.ReferenceAt(1), tags.Schema);
    Storage(set, table.Resolve(1, preview.ReferenceAt(1)), true, true);
    Check(set.Contains(7) && !set.Contains(0), "Set search");
}
using (var frame = new MemoryStream())
{
    foreach (Stream target in new[] { Stream.Null, frame })
    {
        var error = Reject<FrozenTableLimitException>(() =>
            FrozenCollection.CreateMany(target, [large], new(Bytes: size - 1)));
        Check(error.Resource == "encoded collection bytes" && error.Required == size && error.Limit == size - 1 &&
            frame.Length == 0, "Failed to charge the flushed prefix");
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(target, [large with { Count = 2 }]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(target, [large with { Count = 4 }]));
    }
}
using (var stop = new CancellationTokenSource())
{
    IEnumerable<FrozenItem> Cancel()
    {
        foreach (var page in Pages())
        {
            yield return page;
            if (((byte[])page.Item)[^1] == 2) stop.Cancel();
        }
    }
    var error = Reject<OperationCanceledException>(() =>
        FrozenCollection.CreateMany(Stream.Null, [large with { Items = Cancel() }], token: stop.Token));
    Check(error.CancellationToken == stop.Token, "Lost cancellation after hash prefix");
}

byte[] current = Empty("int");
long outputBytes = 0;
for (int i = 0; i < 512; i++)
{
    var previous = current;
    current = Append("int", previous, i);
    outputBytes += current.Length;
    Check(previous.Length == 44 + 4 * i && Count("int", previous) == i, "Append changed prior value");
    Array.Clear(previous);
}
Check(outputBytes == 547840 && current.Length == 2092 && (int)Get("int", current, 0) == 0 &&
    (int)Get("int", current, 511) == 511, "Append snapshot or extent");
var changed = Set("int", current, 0, -1);
Check((int)Get("int", current, 0) == 0 && (int)Get("int", changed, 0) == -1, "Shared integer write");
byte[] payload = [5, 6];
var originalBytes = Append("bytes", Empty("bytes"), payload);
payload[0] = 9;
var updatedBytes = Set("bytes", originalBytes, 0, payload);
Check((byte[])Get("bytes", originalBytes, 0) is [5, 6] && (byte[])Get("bytes", updatedBytes, 0) is [9, 6],
    "Reused caller storage");
int debits = 0;
var metered = Set("bytes", updatedBytes, 0, payload, _ =>
{
    if (++debits == 3) { Array.Clear(updatedBytes); Array.Clear(payload); }
});
Check(debits == 3 && (byte[])Get("bytes", metered, 0) is [9, 6], "Lost snapshot across debit");
Console.WriteLine($"PASS {checks} collection storage checks");
