// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Give.Generated;

if (args is not ["jit" or "disabled" or "aot", "default" or "arm64" or "x64", ..] || args.Length > 3)
    throw new ArgumentException("Expected execution mode, catalog and optional target RID.");
if (args is [_, _, var rid] && RuntimeInformation.RuntimeIdentifier != rid)
    throw new InvalidOperationException($"Requested {rid}, running {RuntimeInformation.RuntimeIdentifier}.");
bool expectJit = args[0] != "aot";
if (RuntimeFeature.IsDynamicCodeCompiled != expectJit)
    throw new InvalidOperationException("Unexpected execution mode.");
if (args[0] == "disabled" && (Vector128.IsHardwareAccelerated || Ssse3.IsSupported ||
    AdvSimd.IsSupported || Popcnt.IsSupported))
    throw new InvalidOperationException("Hardware intrinsics are still enabled.");
if (args[1] == "arm64" && AdvSimd.Arm64.IsSupported || args[1] == "x64" && Ssse3.X64.IsSupported)
    throw new InvalidOperationException("The fallback control must request an unavailable ISA.");

int calls = 0;
void Check(byte[][] inputs, int status, int expected = 0)
{
    int result = -1;
    int actual = Arrays.Run(inputs, out result);
    if (actual != status || result != expected)
        throw new InvalidOperationException($"Case {calls}: expected {status}/{expected}, got {actual}/{result}.");
    calls++;
}

// Read the selected bits directly from bytes. The first word is big endian,
// the second little endian. No word decoding, population count or SIMD here.
void Packet(byte[] left, byte[] right, byte[] samples)
{
    long answer = 2147418112L + 7;
    for (int i = 0; i < left.Length; i += 8)
        for (int bit = 0; bit < 64; bit += 3)
            answer += ((left[i + 7 - bit / 8] ^ right[i + bit / 8]) >> (bit % 8)) & 1;
    foreach (byte value in samples)
        if (value >= 12) answer += value;
    if (answer > int.MaxValue) Check([left, right, samples], 1);
    else Check([left, right, samples], 0, (int)answer);
}

var random = new Random(241);
byte[] Data(int length)
{
    var bytes = new byte[length];
    random.NextBytes(bytes);
    return bytes;
}

// Cross both vector thresholds and every tail independently.
for (int n = 0; n <= 144; n++)
{
    byte[] a = Data(8 * (n % 35)), b = Data(a.Length);
    Packet(a, b, Data(n));
    Packet(a, a, [11, 12, 13, 255]);
}
for (int bit = 0; bit < 64; bit++)
{
    var one = new byte[17 * 8];
    one[bit / 8] = one[one.Length - 8 + bit / 8] = (byte)(1 << (bit % 8));
    Packet(one, new byte[one.Length], []);
    Packet(new byte[one.Length], one, []);
}

var edge = Enumerable.Repeat((byte)255, 257).ToArray();
edge[^1] = 248;
Check([[], [], edge], 0, int.MaxValue);
edge[^1]++;
Check([[], [], edge], 1);
var full = new byte[131066 * 8];
Packet(full, full, new byte[1 << 20]);
Packet(full, Data(full.Length), []);
var over = new byte[full.Length + 8];
Check([over, over, []], 5);
Check([full, over, []], 4);
Check([new byte[65], new byte[65], []], 4);
Check([[], [], new byte[(1 << 20) + 1]], 5);
Check([[], [], null!], 5);
Check([[], []], 5);
Check(null!, 5);

Console.WriteLine($"PASS {calls} packets, {args[0]} {args[1]}, {RuntimeInformation.ProcessArchitecture}, " +
    $"Vector128={Vector128.IsHardwareAccelerated}, SSSE3.X64={Ssse3.X64.IsSupported}, " +
    $"AdvSimd.Arm64={AdvSimd.Arm64.IsSupported}");
