// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using static Monad.Computation.Frozen.OwnedColumn;

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
    checks++;
}
void Reject<T>(Action action, Exception? same = null) where T : Exception
{
    try { action(); }
    catch (T e) when (e.GetType() == typeof(T) && (same == null || ReferenceEquals(e, same))) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

static bool Equal(object a, object b) => (a,b) switch
{
    (byte[] x, byte[] y) => x.SequenceEqual(y),
    (string[] x, string[] y) => x.SequenceEqual(y),
    _ => a.Equals(b)
};

// Independent descriptor, header and cell vectors. Never ask the production
// codec for the expected bytes.
static byte[] Header(string port, int count)
{
    static byte[] Digest(string suffix) => SHA256.HashData(Encoding.UTF8.GetBytes("give.frozen.type.v1\0" + suffix));
    string id = Convert.ToHexStringLower(Digest("owned-tree-le.v1\0scalar\0" + port));
    byte[] header = [.. "GIVECOL1"u8, .. Digest("collection-le.v1\0Array\0" + id + "\0"), 0, 0, 0, 0];
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), count);
    return header;
}

static byte[] Frozen(string port, params object[] items)
{
    var schema = FrozenCollectionSchema.Array(FrozenShape.Scalar(port));
    using var stream = new MemoryStream();
    var index = FrozenCollection.Create(stream, schema, items.Select(value => new FrozenItem(value)));
    stream.Position = 0;
    var table = FrozenTable.Load(stream, index.Pin, new());
    var view = table.Resolve(0, index.ReferenceAt(0));
    var raw = new byte[view.Count];
    view.CopyTo(raw);
    return raw;
}

(string Port, object First, string Hex, object Last)[] vectors =
[
    ("bool", true, "01", false), ("bit", new Bit(0), "00", new Bit(1)),
    ("char", new Rune(0x1F680), "80F60100", new Rune(0x10FFFF)),
    ("sbyte", sbyte.MinValue, "80", sbyte.MaxValue), ("byte", byte.MaxValue, "FF", byte.MinValue),
    ("short", (short)-2, "FEFF", short.MinValue), ("ushort", (ushort)0xFEDC, "DCFE", ushort.MaxValue),
    ("int", int.MinValue, "00000080", int.MaxValue), ("uint", 0x89ABCDEFu, "EFCDAB89", uint.MaxValue),
    ("long", long.MinValue, "0000000000000080", long.MaxValue),
    ("ulong", 0x89ABCDEF01234567UL, "67452301EFCDAB89", ulong.MaxValue),
    ("bytes", new byte[] { 0, 0xff, 8 }, "0300000000FF08", Array.Empty<byte>()),
    ("text", "é\0🚀", "07000000C3A900F09F9A80", ""),
    ("lines", new[] { "é", "" }, "0A00000002000000C3A900000000", Array.Empty<string>())
];
foreach (var (port, first, hex, last) in vectors)
{
    byte[] empty = Empty(port);
    Check(empty.SequenceEqual(Header(port, 0)) && empty.SequenceEqual(Frozen(port)), port + " header");
    Check(Count(port, empty) == 0, port + " count");
    Reject<ArgumentOutOfRangeException>(() => Get(port, empty, 0));
    Reject<ArgumentOutOfRangeException>(() => Set(port, empty, 0, first));
    var one = Append(port, empty, first);
    Check(one.SequenceEqual(Header(port, 1).Concat(Convert.FromHexString(hex))), port + " known vector");
    Check(empty.SequenceEqual(Empty(port)), "Mutated empty " + port);
    var three = Append(port, Append(port, one, last), first);
    Check(Count(port, three) == 3 && three.SequenceEqual(Frozen(port, first, last, first)), port + " append");
    Check(Equal(Get(port, three, 0), first) && Equal(Get(port, three, 1), last) &&
        Equal(Get(port, three, 2), first), port + " read");
    var replaced = Set(port, three, 1, first);
    Check(replaced.SequenceEqual(Frozen(port, first, first, first)), port + " replace");
    Check(Set(port, replaced, 0, last).SequenceEqual(Frozen(port, last, first, first)), port + " prefix");
    Check(Set(port, replaced, 2, last).SequenceEqual(Frozen(port, first, first, last)), port + " suffix");
    Check(three.SequenceEqual(Frozen(port, first, last, first)), port + " persistent");
    Reject<ArgumentOutOfRangeException>(() => Get(port, three, int.MinValue));
    Reject<ArgumentOutOfRangeException>(() => Set(port, three, int.MaxValue, first));
    Reject<InvalidDataException>(() => Set(port, three, 0, null!));
    foreach (var other in vectors.Where(v => v.Port != port))
    {
        Reject<InvalidDataException>(() => Count(other.Port, three));
        Reject<InvalidDataException>(() => Append(port, empty, other.First));
    }
    for (int i = 0; i < one.Length; i++) Reject<InvalidDataException>(() => Count(port, one[..i]));
    Reject<InvalidDataException>(() => Count(port, [.. one, 0]));
}

// Malformed data outranks Bounds, even if the first item was decodable.
void Invalid(string port, byte[] input, object value)
{
    var charges = new List<long>();
    Reject<InvalidDataException>(() => Count(port, input, charges.Add));
    Reject<InvalidDataException>(() => Get(port, input, 0, charges.Add));
    Reject<InvalidDataException>(() => Get(port, input, -1, charges.Add));
    Reject<InvalidDataException>(() => Append(port, input, value, charges.Add));
    Reject<InvalidDataException>(() => Set(port, input, int.MaxValue, value, charges.Add));
    Check(input.Length is < 44 or > 1048576 ? charges.Count == 0 :
        charges.SequenceEqual(Enumerable.Repeat((long)input.Length, 5)), "Missing failed scan debit.");
}
foreach (var bad in new[] { "", "Int", "string", "view", "record.X.a.int", "int\0", null! })
{
    Reject<InvalidDataException>(() => Empty(bad));
    Reject<InvalidDataException>(() => Count(bad, Empty("int")));
}
Reject<InvalidDataException>(() => Count("byte", null!));
Reject<InvalidDataException>(() => Count("byte", (byte[])(object)new sbyte[44]));
Reject<InvalidDataException>(() => Append("bytes", Empty("bytes"), new sbyte[] { 3 }));
Reject<InvalidDataException>(() => Append("char", Empty("char"), 'x'));
Reject<InvalidDataException>(() => Append("lines", Empty("lines"), new string[] { null! }));
Reject<InvalidDataException>(() => Append("text", Empty("text"), "\uD800"));
Reject<InvalidDataException>(() => Append("lines", Empty("lines"), new[] { "abc", "\uDFFF" }));
foreach (int n in new[] { -1, int.MinValue, 1, 1 << 20, (1 << 20) + 1, int.MaxValue })
    Invalid("int", Header("int", n), 0);
foreach (int offset in new[] { 0, 7, 8, 39 })
{
    var bad = Empty("int");
    bad[offset] ^= 1;
    Invalid("int", bad, 0);
}
foreach (var schema in new[] { FrozenCollectionSchema.Set(FrozenShape.Scalar("int")),
    FrozenCollectionSchema.Map(FrozenShape.Scalar("int"), FrozenShape.Scalar("int")) })
{
    var bad = Empty("int");
    Convert.FromHexString(schema.TypeId).CopyTo(bad, 8);
    Invalid("int", bad, 0);
}
Invalid("bool", [.. Header("bool", 2), 0, 2], true);
Invalid("bit", [.. Header("bit", 2), 1, 255], new Bit(0));
Invalid("char", [.. Header("char", 2), 65, 0, 0, 0, 0, 216, 0, 0], new Rune(0));
Invalid("char", [.. Header("char", 2), 65, 0, 0, 0, 0, 0, 17, 0], new Rune(0));
Invalid("bytes", [.. Header("bytes", 2), 0, 0, 0, 0, 255, 255, 255, 255], Array.Empty<byte>());
Invalid("bytes", [.. Header("bytes", 2), 0, 0, 0, 0, 255, 255, 255, 127], Array.Empty<byte>());
Invalid("text", [.. Header("text", 2), 0, 0, 0, 0, 2, 0, 0, 0, 0xc0, 0x80], "");
Invalid("lines", [.. Header("lines", 2), 0, 0, 0, 0, 5, 0, 0, 0, 1, 0, 0, 0, 0xff], Array.Empty<string>());
Invalid("lines", [.. Header("lines", 2), 0, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0], Array.Empty<string>());

// Mutations after an earlier successful operation must be observed on retry.
var flipped = Append("bool", Empty("bool"), true);
Check(Count("bool", flipped) == 1, "Initial scan.");
flipped[44] = 2;
Invalid("bool", flipped, true);
var payload = new byte[] { 7 };
var octets = Append("bytes", Empty("bytes"), payload);
payload[0] = 5;
((byte[])Get("bytes", octets, 0))[0] = 3;
Check(Equal(Get("bytes", octets, 0), new byte[] { 7 }), "Aliased octets.");
var words = new[] { "é" };
var lines = Append("lines", Empty("lines"), words);
words[0] = "changed";
((string[])Get("lines", lines, 0))[0] = "changed";
Check(Equal(Get("lines", lines, 0), new[] { "é" }), "Aliased lines.");

// An exact-limit variable cell and the largest possible fixed row count.
const int maxBytes = 1 << 20;
var full = Append("bytes", Empty("bytes"), new byte[maxBytes - 48]);
Check(full.Length == maxBytes && ((byte[])Get("bytes", full, 0)).Length == maxBytes - 48, "Byte limit.");
Reject<InvalidDataException>(() => Append("bytes", full, Array.Empty<byte>()));
Reject<InvalidDataException>(() => Set("bytes", full, 0, new byte[maxBytes - 47]));
Check(Set("bytes", full, 0, Array.Empty<byte>()).Length == 48, "Smaller replacement.");
Invalid("bytes", Frozen("bytes", new byte[maxBytes - 47]), Array.Empty<byte>());
var dense = new byte[maxBytes];
Header("byte", maxBytes - 44).CopyTo(dense, 0);
Check(Count("byte", dense) == maxBytes - 44, "Dense bytes.");
Check(Set("byte", dense, maxBytes - 45, (byte)123)[^1] == 123, "Last dense cell.");
Reject<InvalidDataException>(() => Append("byte", dense, (byte)1));
var many = Enumerable.Repeat("", 65536).ToArray();
var complete = Append("lines", Empty("lines"), many);
Check(((string[])Get("lines", complete, 0)).Length == 65536, "Line count.");
Reject<InvalidDataException>(() => Append("lines", Empty("lines"), new string[65537]));
byte[] tooMany = [.. complete, 0, 0, 0, 0];
BinaryPrimitives.WriteInt32LittleEndian(tooMany.AsSpan(44), 4 * 65537);
Invalid("lines", tooMany, many);
var unicode = new string('é', (maxBytes - 48) / 2);
Check(Append("text", Empty("text"), unicode).Length == maxBytes, "UTF-8 limit.");
Reject<InvalidDataException>(() => Append("text", Empty("text"), unicode + "x"));
Reject<InvalidDataException>(() => Append("lines", Empty("lines"), new[] { unicode }));

// The meter can refuse each scan or output before work. Do not wrap a policy
// or cancellation exception as a value failure, even during a malformed scan.
void Cost(Action<Action<long>> operation, params long[] expected)
{
    var actual = new List<long>();
    operation(actual.Add);
    Check(actual.SequenceEqual(expected), $"Cost [{string.Join(',', actual)}] expected [{string.Join(',', expected)}]");
    for (int stop = 0; stop < expected.Length; stop++)
    {
        var refusal = new OperationCanceledException();
        int calls = 0;
        Reject<OperationCanceledException>(() => operation(n =>
        {
            if (calls++ == stop) throw refusal;
        }), refusal);
        Check(calls == stop + 1, "Work continued after refusal.");
    }
}

// These eight scalar domains have a value for every word. Derive the width
// independently from the known wire vector, including the unsigned high bit.
foreach (var (port, first, hex, last) in vectors)
{
    if (port is "bit" or "bool" or "char" or "text" or "lines" or "bytes") continue;
    var word = Convert.FromHexString(hex);
    int width = word.Length;
    byte[] triple = [.. Header(port, 3), .. word, .. new byte[width], .. word];
    Invalid(port, triple[..^1], first);
    Invalid(port, [.. triple, 0], first);
    foreach (int count in new[] { 0, 2, 4, 1 << 20, int.MaxValue })
        Invalid(port, [.. Header(port, count), .. triple.AsSpan(44)], first);
    Reject<ArgumentOutOfRangeException>(() => Set(port, triple, -1, null!));
    Reject<ArgumentOutOfRangeException>(() => Set(port, triple, int.MaxValue, null!));

    // The largest aligned column has four bytes of unused capacity for
    // eight-byte cells. Neither partial words nor another row fit.
    int capacity = (maxBytes - 44) / width;
    var packed = new byte[44 + capacity * width];
    Header(port, capacity).CopyTo(packed, 0);
    packed.AsSpan(44).Fill(0xff);
    foreach (int i in new[] { 0, capacity / 2, capacity - 1 })
    {
        int offset = 44 + i * width;
        word.CopyTo(packed, offset);
        Check(Equal(Get(port, packed, i), first), "Misaligned selection " + port);
        var changed = Set(port, packed, i, last);
        Check(Equal(Get(port, changed, i), last) && changed.AsSpan(0, offset).SequenceEqual(packed.AsSpan(0, offset)) &&
            changed.AsSpan(offset + width).SequenceEqual(packed.AsSpan(offset + width)), "Changed neighbors " + port);
        changed[offset] ^= 1;
        Check(Equal(Get(port, packed, i), first), "Aliased fixed write " + port);
    }
    Check(Count(port, packed) == capacity, "Wrong aligned capacity " + port);
    Reject<ArgumentOutOfRangeException>(() => Get(port, packed, capacity));
    Reject<InvalidDataException>(() => Append(port, packed, last));
    Cost(c => Get(port, packed, capacity - 1, c), packed.Length);
    Cost(c => Set(port, triple, 1, last, c), triple.Length, triple.Length);
    Cost(c => Append(port, triple, first, c), triple.Length, triple.Length + width);

    // Input debit precedes validation. The output debit may destroy the
    // caller's array but cannot change any part of the already accepted value.
    byte[] mutable = (byte[])triple.Clone();
    Check(Equal(Get(port, mutable, 1, _ => word.CopyTo(mutable, 44 + width)), first), "Early read " + port);
    Reject<InvalidDataException>(() => Count(port, mutable, _ => mutable[8] ^= 1));
    Reject<InvalidDataException>(() => Get(port, mutable, 0));
    foreach (bool append in new[] { false, true })
    {
        mutable = (byte[])triple.Clone();
        int phase = 0;
        void Mutate(long _)
        {
            if (++phase == 1) word.CopyTo(mutable, 44 + width);
            else Array.Clear(mutable);
        }
        var written = append ? Append(port, mutable, last, Mutate) : Set(port, mutable, 0, last, Mutate);
        var expected = append ? Frozen(port, first, first, first, last) : Frozen(port, last, first, first);
        Check(phase == 2 && written.SequenceEqual(expected), "Callback changed integer write " + port);
        Reject<InvalidDataException>(() => Count(port, mutable));
    }
}

Cost(c => Count("byte", dense, c), maxBytes);
Cost(c => Get("byte", dense, 10, c), maxBytes);
Cost(c => Set("byte", dense, 10, (byte)0, c), maxBytes, maxBytes);
Cost(c => Get("bytes", octets, 0, c), 49, 1);
Cost(c => Get("lines", lines, 0, c), 54, 6);
Cost(c => Append("int", Empty("int"), -3, c), 44, 48);
Cost(c => Append("bytes", Empty("bytes"), payload, c), 44, 1, 49);
Cost(c => Append("text", Empty("text"), "🚀", c), 44, 4, 52);
Cost(c => Set("lines", lines, 0, new[] { "a", "é🚀" }, c), 54, 8, 2, 6, 63);
Cost(c => Reject<InvalidDataException>(() => Append("text", Empty("text"), "\uD800", c)), 44, 2);
Cost(c => Reject<InvalidDataException>(() => Append("lines", Empty("lines"), new[] { "", "\uD800" }, c)), 44, 8, 2);
Cost(c => Reject<InvalidDataException>(() => Append("text", Empty("text"), unicode + "x", c)), 44, 2L * (unicode.Length + 1));
Cost(c => Reject<InvalidDataException>(() => Append("bytes", full, Array.Empty<byte>(), c)), maxBytes);
Cost(c => Reject<ArgumentOutOfRangeException>(() => Get("bool", Empty("bool"), 0, c)), 44);
var refusal = new InvalidOperationException("Test policy.");
Reject<InvalidOperationException>(() => Count("bool", flipped, _ => throw refusal), refusal);

int stage = 0;
var snap = Get("bytes", octets, 0, _ => { if (++stage == 2) octets[^1] = 1; });
Check(Equal(snap, new byte[] { 7 }), "Changed data during read callback.");
stage = 0;
var result = Append("lines", lines, words, _ =>
{
    if (++stage == 3) { lines[0] = 0; words[0] = "\uD800"; }
});
Check(Equal(Get("lines", result, 0), new[] { "é" }) &&
    Equal(Get("lines", result, 1), new[] { "changed" }), "Changed data during write callback.");
Console.WriteLine($"PASS {checks} owned column checks across {vectors.Length} scalar types");
