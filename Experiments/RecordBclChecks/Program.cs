// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Give.Bcl;

using var vectors = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors.json")));
var root = vectors.RootElement;
if (root.GetProperty("schema").GetString() != "give.record-bcl.v1")
    throw new Exception("Unexpected vector schema.");

var cases = root.GetProperty("cases");
foreach (var test in cases.EnumerateArray())
{
    var op = test.GetProperty("op").GetString();
    var suffix = Convert.FromHexString(test.GetProperty("hex").GetString()!);
    int prefix = test.TryGetProperty("prefixZeros", out var zeros) ? zeros.GetInt32() : 0;
    var bytes = new byte[prefix + suffix.Length];
    suffix.CopyTo(bytes, prefix);
    bool invalid = test.TryGetProperty("error", out var error);
    if (invalid == test.TryGetProperty("value", out var expected) ||
        (invalid && error.GetString() != "invalid-data"))
        throw new Exception($"Invalid expectation in {test}");
    try
    {
        int value = op switch
        {
            "Lines.NextLine" => Records.NextLine(bytes, default),
            "Lines.NextBlock" => Records.NextBlock(bytes, default),
            "Http.Status" => Records.Status(bytes),
            "Numbers.Int32" => Records.Int32(bytes),
            _ => throw new Exception($"Unknown operation in {test}")
        };
        if (invalid || expected.GetInt32() != value)
            throw new Exception($"Got {value} for {test}");
    }
    catch (InvalidDataException) when (invalid) { }
}

// Independently derive every cut from the original byte offsets, including EOF.
var random = new Random(20026);
foreach (int length in new[] { 0, 1, 32767, 32768, 32769, 65537, 300001 })
{
    var data = new byte[length];
    CheckCuts(data);
    random.NextBytes(data);
    CheckCuts(data);
    Array.Fill(data, (byte)'\n');
    CheckCuts(data);
}

using var cancellation = new CancellationTokenSource();
cancellation.Cancel();
foreach (var data in new[] { Array.Empty<byte>(), new byte[32769] })
foreach (bool block in new[] { true, false })
{
    try
    {
        if (block) Records.NextBlock(data, cancellation.Token);
        else Records.NextLine(data, cancellation.Token);
        throw new Exception("Ignored requested cancellation.");
    }
    catch (OperationCanceledException e) when (e.CancellationToken == cancellation.Token) { }
}

// Check each possible byte in the three digits and message separator against LogScan.
for (int position = 0; position < 4; position++)
for (int b = 0; b <= 255; b++)
{
    var line = "200 message\r\n"u8.ToArray();
    line[position] = (byte)b;
    bool valid = line[3] == ' ' &&
        Utf8Parser.TryParse(line.AsSpan(0, 3), out int code, out int used) &&
        used == 3 && code is >= 100 and <= 599;
    try
    {
        int value = Records.Status(line);
        if (!valid || value != int.Parse(Encoding.ASCII.GetString(line, 0, 3), CultureInfo.InvariantCulture))
            throw new Exception($"Wrong status for {Convert.ToHexString(line)}");
    }
    catch (InvalidDataException) when (!valid) { }
}

for (int i = 0; i < 10000; i++)
{
    int n = (int)random.NextInt64(int.MinValue, 1L + int.MaxValue);
    string ending = (i % 4) switch { 0 => "", 1 => "\n", 2 => "\r", _ => "\r\n" };
    var line = Encoding.ASCII.GetBytes(n.ToString(CultureInfo.InvariantCulture) + ending);
    if (Records.Int32(line) != n) throw new Exception($"Wrong round trip for {n}");
}
Console.WriteLine($"PASS {cases.GetArrayLength()} vectors, 21 cut traversals, 4 cancellations, " +
    "1024 status mutations, 10000 integer round trips.");

static void CheckCuts(byte[] data)
{
    int blockStart = 0, lineStart = 0;
    for (int i = 0; i < data.Length; i++)
    {
        bool eof = i == data.Length - 1;
        if (data[i] != '\n' && !eof) continue;
        if (Records.NextLine(data.AsSpan(lineStart), default) != i + 1 - lineStart)
            throw new Exception($"Wrong line at {lineStart}");
        lineStart = i + 1;
        if (!eof && i - blockStart < 32768) continue;
        if (Records.NextBlock(data.AsSpan(blockStart), default) != i + 1 - blockStart)
            throw new Exception($"Wrong block at {blockStart}");
        blockStart = i + 1;
    }
    if (blockStart != data.Length || lineStart != data.Length)
        throw new Exception("Incomplete traversal.");
}
