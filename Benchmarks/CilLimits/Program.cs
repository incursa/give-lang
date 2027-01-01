using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Bench;

if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Expected little-endian inputs.");
int[] data = MemoryMarshal.Cast<byte, int>(File.ReadAllBytes(args[0])).ToArray();
if (data.Length != 2 * 65536) throw new InvalidDataException("Expected 65,536 complete pairs.");
int count = int.Parse(args[1]);
(int, string, Func<int, int, int>)[] cases = [
    (30, "Linear32", Limits.Linear32), (31, "Linear33", Limits.Linear33),
    (29, "Branch32", Limits.Branch32), (30, "Branch33", Limits.Branch33),
    (28, "Fan64", Limits.Fan64), (28, "Fan66", Limits.Fan66),
    (0, "Shared64", Limits.Shared64), (0, "Shared66", Limits.Shared66),
    (29, "Base31", Limits.Base31), (29, "Dead32", Limits.Dead32),
    (30, "UnusedDivision", Limits.UnusedDivision), (30, "Cross", Limits.Cross),
    (30, "Nested", Limits.Nested), (30, "Serial", Limits.Serial),
    (0, "Count8", static (x, k) => Limits.Count8((byte)x, (byte)(x >> 8), (byte)(x >> 16), (byte)(x >> 24),
        (byte)k, (byte)(k >> 8), (byte)(k >> 16), (byte)(k >> 24), 32)),
    (0, "Detect", static (x, k) => Limits.Detect((int)((uint)x % 14401), 14400, (int)((uint)k % 101)))
];
try { Limits.Detect(1, 0, 98); throw new Exception("A demanded zero divisor did not fail."); }
catch (InvalidDataException) { }
for (int mask = 0; mask < 256; mask++)
{
    int Pixel(int i) => (mask & (1 << i)) != 0 ? 31 : 32;
    if (Limits.Count8(Pixel(0), Pixel(1), Pixel(2), Pixel(3), Pixel(4), Pixel(5), Pixel(6), Pixel(7), 32)
        != System.Numerics.BitOperations.PopCount((uint)mask)) throw new InvalidDataException("Pixel threshold changed.");
}
Console.WriteLine("blackframe 256 1");
Console.WriteLine($"host {Environment.Version} {Environment.ProcessorCount} {RuntimeInformation.ProcessArchitecture}");

// Independent arithmetic and corner cases are outside every measured region.
// No expected values come from the compiler or from the other deployment.
foreach (var (length, name, fn) in cases)
{
    int Expected(int x, int k)
    {
        if (name == "Count8")
        {
            int dark = 0;
            ulong pixels = (uint)x | (ulong)(uint)k << 32;
            for (int i = 0; i < 8; i++, pixels >>= 8) if ((pixels & 255) < 32) dark++;
            return dark;
        }
        if (name == "Detect")
        {
            long scaled = (uint)x % 14401 * 100L;
            return scaled < (uint)k % 101 * 14400L ? 0 : (int)(scaled / 14400) + 1;
        }
        if (name == "Shared64") return k == 0 ? x : unchecked(31 * x);
        if (name == "Shared66") return k == 0 ? x : unchecked(32 * x);
        if ((name.StartsWith("Branch", StringComparison.Ordinal) || name.StartsWith("Fan", StringComparison.Ordinal))
            && k == 0) return x;
        int v = x;
        for (int i = 0; i < length; i++)
            v = unchecked(i % 2 == 0 ? v + k : v * k);
        return name switch
        {
            "Fan64" => unchecked(v + x + k),
            "Fan66" => unchecked(v + (x + k) * k),
            "Cross" => unchecked((k != 0 ? v : x) + v),
            "Nested" => unchecked(x == 0 ? k : k != 0 ? v + x : v - x),
            _ => v
        };
    }
    void Check(int x, int k)
    {
        if (fn(x, k) != Expected(x, k))
            throw new InvalidDataException($"Wrong {name}({x}, {k}).");
    }
    for (int i = 0; i < data.Length; i += 2) Check(data[i], data[i + 1]);
    foreach (int x in new[] { int.MinValue, -1, 0, 1, int.MaxValue })
    foreach (int k in new[] { int.MinValue, -1, 0, 1, int.MaxValue })
        Check(x, k);
    Console.WriteLine($"checked {name} {data.Length / 2 + 25}");
#if !NATIVE
    // Read the actual persisted bodies to check the compiler's explanation.
    var type = typeof(Limits);
    var method = type.GetMethod(name)!;
    var frame = type.GetNestedType($"<{name}>Frame", BindingFlags.NonPublic);
    var regions = type.GetNestedType($"<{name}>Regions", BindingFlags.NonPublic);
    var parts = (frame ?? regions)?.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance |
        BindingFlags.DeclaredOnly) ?? [];
    int bytes = parts.Append(method).Sum(m => m.GetMethodBody()!.GetILAsByteArray()!.Length);
    int hint = method.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining) ? 1 : 0;
    int helpers = regions == null ? 0 : parts.Count(m => m.Name.StartsWith("Get", StringComparison.Ordinal));
    string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
    Console.WriteLine($"shape {name} {hint} {bytes} {(frame != null ? parts.Length : 0)} {helpers} {hash}");
#endif
}

var results = new List<(int Block, string Name, uint Hash, long Ticks, long Bytes)>((count + 4) * cases.Length);
for (int block = count == 0 ? 0 : -4; block < count; block++)
{
    for (int j = 0; j < cases.Length; j++)
    {
        var (_, name, fn) = cases[(block & 1) == 0 ? j : cases.Length - j - 1];
        uint hash = 2166136261;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < data.Length; i += 2)
            hash = unchecked((hash ^ (uint)fn(data[i], data[i + 1])) * 16777619);
        long ticks = Stopwatch.GetTimestamp() - start;
        results.Add((block, name, hash, ticks, GC.GetAllocatedBytesForCurrentThread() - allocated));
    }
}
foreach (var r in results)
    Console.WriteLine($"batch {r.Block} {r.Name} {r.Hash} {r.Ticks} {Stopwatch.Frequency} {r.Bytes}");
