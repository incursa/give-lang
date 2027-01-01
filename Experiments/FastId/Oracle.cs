// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Built in a temporary directory against the unmodified Incursa.Types sources.
global using System.Diagnostics.CodeAnalysis;
global using System.Text.Json.Serialization;
global using System.Text.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Incursa;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const long max = (1L << 34) - 1;
var rng = new Random(20251215);
var seen = new HashSet<string>(StringComparer.Ordinal);
void Case(string entry, string[] args, string? value)
{
    Console.WriteLine(JsonSerializer.Serialize(new { entry, args, value }));
}

void Parse(string input)
{
    if (!seen.Add(input)) return;
    var ok = FastId.TryParse(input, out var parsed);
    Case("Migration.Lookup", [input], ok ? $"{parsed.Value}:{parsed.Encoded}" : "invalid");
    string exact = "invalid";
    if (input.Length is > 0 and <= 13)
    {
        try
        {
            var bits = FastId.CrockfordBase32.DecodeToInt64(input);
            exact = $"{FastId.LongBitShuffler.UnshuffleBits(bits)}:{input.ToUpperInvariant()}";
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { }
    }
    Case("Migration.DecodeId", [input], exact);
}

// Keep the original corpus stable. Exercise each ASCII character in a full
// word both before and after the high-bit check, with separate decode policy.
if (args is ["--digits"])
{
    for (int i = 0; i < 128; i++)
    {
        var c = (char)i;
        Parse(c.ToString());
        Parse($"{c}ZZZZZZZZZZZZ");
        Parse($"FZZZZZZZZZZZ{c}");
    }
    foreach (var input in new[] { "!ZZZ", "a\n", "\u0085a\u0085", "\uFEFFa", "a\uFEFF", "a\u0085b",
        " iOl ", "Fzzzzzzzzzzzz", " FZZZZZZZZZZZZ", "🎸", "A🎸", "0000000000002", "00000000000002" })
        Parse(input);
    return;
}

var values = new HashSet<long> { long.MinValue, long.MaxValue, -1, 0, 1, 42, 80, 256 };
for (int i = 0; i < 64; i++) { values.Add(1L << i); values.Add(~(1L << i)); }
for (int i = 0; i < 256; i++) values.Add(BitConverter.ToInt64(RandomBytes(8)));
foreach (long n in values.Order())
{
    var raw = n.ToString();
    var spelling = FastId.From(n).Encoded;
    var json = JsonSerializer.Serialize(FastId.From(n));
    var fromJson = JsonSerializer.Deserialize<FastId>(json);
    if (JsonSerializer.Deserialize<string>(json) != spelling || fromJson != FastId.Parse(spelling, CultureInfo.InvariantCulture))
        throw new InvalidOperationException($"JSON disagrees with TryParse at {n}");
    if (n == 2) Console.Error.WriteLine($"C# JSON round trip: {n} -> {json} -> {fromJson.Value}");
    Case("Incursa.Ids.Shuffle", [raw], FastId.LongBitShuffler.ShuffleBits(n).ToString());
    Case("Incursa.Ids.Encode", [raw], spelling);
    Case("Incursa.Ids.Timestamp", [raw], ((ulong)n >> 30).ToString());
    Parse(raw);
    Parse(spelling);
    Parse(spelling.ToLowerInvariant());
}
foreach (var s in new[] { "", " ", "00", "iOl", " 80 ", "FZZZZZZZZZZZZ", "G000000000000",
    "Z000000000000", "00000000000001", "000000000000000000000000001", "1U", "a-b", "abc def",
    "-9223372036854775809", "9223372036854775808", " -0012 ", "+", "-", "1\0", "1 \0", "1\0 ",
    "0x10", "🧮", "Ａ", "A\uFEFF", "\u0085a", " +000000000000000000001\r\n", new string('0', 2048) + "1" })
    Parse(s);
foreach (var c in Enumerable.Range(0, 128).Select(i => (char)i).Concat("\u0085\u00a0\u1680\u2002\u2007\u2028\u2029\u202f\u205f\u3000\ufeff"))
{
    Parse($"{c}a{c}");
    Parse($"0{c}1");
    Parse($"{c}2{c}");
}
foreach (long limit in new long[] { 0, 1, 16934400, 1L << 33, max })
{
    foreach (long entropy in new long[] { 0, 1, -1, long.MinValue, long.MaxValue })
        Case("Incursa.Ids.Compose", [limit.ToString(), entropy.ToString()],
            ((limit << 30) | (entropy & 0x3fffffff)).ToString());
    var until = FastId.CustomEpoch.AddSeconds(limit);
    foreach (var guid in Enumerable.Range(0, 24).Select(_ => new Guid(RandomBytes(16)))
             .Append(Guid.Empty).Append(Guid.Parse("1a721394-6a63-4a55-89e5-8246c63749d2")).Append(Guid.AllBitsSet))
    {
        var expected = FastId.FromGuidWithinTimestampRange(guid, until);
        string[] arguments = [Convert.ToBase64String(guid.ToByteArray()), limit.ToString()];
        Case("Incursa.Ids.FromGuid", arguments, expected.Value.ToString());
        Case("Migration.Migrate", arguments, expected.Encoded);
    }
    foreach (string s in new[] { "Ada", "a\0b", "Café", "Cafe\u0301", "📦", new string('x', 4096) })
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        Case("Incursa.Ids.FromDigest", [Convert.ToBase64String(digest), limit.ToString()],
            FastId.FromStringWithinTimestampRange(s, until).Value.ToString());
    }
}
foreach (long invalid in new long[] { -1, max + 1, long.MaxValue, long.MinValue })
{
    Case("Incursa.Ids.Compose", [invalid.ToString(), "0"], null);
    Case("Incursa.Ids.FromGuid", [Convert.ToBase64String(new byte[16]), invalid.ToString()], null);
    Case("Incursa.Ids.FromDigest", [Convert.ToBase64String(new byte[32]), invalid.ToString()], null);
}
foreach (var length in new[] { 0, 1, 15, 17, 31, 33 })
{
    var bytes = Convert.ToBase64String(new byte[length]);
    Case("Incursa.Ids.FromGuid", [bytes, "1"], null);
    Case("Incursa.Ids.FromDigest", [bytes, "1"], null);
}

byte[] RandomBytes(int count)
{
    var bytes = new byte[count];
    rng.NextBytes(bytes);
    return bytes;
}
