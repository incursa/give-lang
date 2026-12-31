using System.Buffers.Binary;
using Bench;
#if ADAPTIVE
using Monad.Runtime;
#endif

static int XorShift(int seed, int rounds)
{
    var x = unchecked((uint)seed);
    for (int i = 0; i < rounds; i++)
    {
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
    }
    return unchecked((int)x);
}

#if ADAPTIVE
// Separate process so prior small vectors cannot affect the initial profile.
if (args is ["policy"])
{
    foreach (int workers in new[] { 2, 2, 2, 2, 1 })
    {
        using var policy = CpuExecution.Limit(workers);
        using var trace = CpuExecution.Trace();
        var pair = unchecked((uint)Rules.Pair(123456789, 987654321, 8000000, XorShift));
        var events = trace.Snapshot();
        if (pair != 2918781402u || events.Length != 4 ||
            events.Any(e => e.Export != "Pair" || e.Reason != events[0].Reason) ||
            !events.GroupBy(e => e.Slot).Select(g => string.Join(",", g.Select(e => e.Phase)))
                   .SequenceEqual(["start,end", "start,end"]))
            throw new InvalidDataException("Adaptive fork disagrees with Pair.");
        Console.WriteLine(events[0].Reason);
    }
    return 0;
}
#endif

if (args is ["batch", var path])
{
    byte[] data = File.ReadAllBytes(path);
    if (data.Length == 0 || data.Length % 8 != 0) return 2;
    uint hash = 2166136261;
    for (int i = 0; i < data.Length; i += 8)
    {
        int left = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
        int right = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i + 4));
        hash = unchecked((hash ^ (uint)Rules.Dense(left, right)) * 16777619);
    }
    Console.WriteLine($"{{\"rows\":{data.Length/8},\"digest\":{hash}}}");
    return 0;
}
if (args is not ["check"]) return 2;

while (Console.ReadLine() is { } line)
{
    var values = line.Split(' ').Select(x => unchecked((int)uint.Parse(x))).ToArray();
    int a = values[0], b = values[1], n = values[2], calls = 0;
    int Spin(int seed, int rounds)
    {
        Interlocked.Increment(ref calls);
        return XorShift(seed, rounds);
    }
    int pair = Rules.Pair(a,b,n,Spin);
    if (calls != 2) throw new InvalidDataException("Expected two callbacks.");
    int shared = Rules.Shared(a,n,Spin);
    if (calls != 3) throw new InvalidDataException("Shared slot evaluated twice.");
    int unused = Rules.Unused(a,n,Spin);
    if (calls != 3) throw new InvalidDataException("Unused callback invoked.");
    Console.WriteLine($"{(uint)Rules.Dense(a,b)} {(uint)Rules.Pick(a,a,b)} {(uint)pair} {(uint)shared} {(uint)unused}");
}
return 0;
