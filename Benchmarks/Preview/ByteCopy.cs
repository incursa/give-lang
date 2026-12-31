using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Runtime;

// Reproduce Benchmarks/Memory/Kernels.cs's source and host-private-copy.
// Keep the original callback and final-byte observation. Lengthen each
// batch to amortize per-sample clocks and expose GC in the samples.
var input = new byte[32 * 96 * 1024 + 173];
uint state = 123456789;
for (int i = 0; i < input.Length; i++)
{
    state ^= state << 13;
    state ^= state >> 17;
    state ^= state << 5;
    input[i] = (byte)state;
}
var samples = new List<object>();
var checks = new List<object>();
foreach (int length in new[] { 4096, 98304, 1048576 })
{
    byte[] bytes = input[..length];
    Func<int> copy = () => Library.Validate(bytes)[^1];
    if (copy() != bytes[^1]) throw new InvalidDataException("Wrong initial copy.");
    // Check contents, ownership and cost of a single warm call separately
    // from the much longer batches that also observe garbage collections.
    long before = GC.GetAllocatedBytesForCurrentThread();
    byte[] snapshot = Library.Validate(bytes);
    long single = GC.GetAllocatedBytesForCurrentThread() - before;
    if (ReferenceEquals(snapshot, bytes) || !snapshot.AsSpan().SequenceEqual(bytes))
        throw new InvalidDataException("Wrong private snapshot.");
    checks.Add(new { length, single, content = Convert.ToHexString(SHA256.HashData(snapshot)) });
    int count = 16 * (1048576 / length);
    for (int block = -2; block < 9; block++)
    {
        long checksum = 0;
        int gc = GC.CollectionCount(2);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++) checksum += copy();
        long ticks = Stopwatch.GetTimestamp() - start;
        long total = GC.GetAllocatedBytesForCurrentThread() - allocated;
        int collections = GC.CollectionCount(2) - gc;
        if (checksum != count * bytes[^1]) throw new InvalidDataException("Changed copy output.");
        samples.Add(new { length, block, count, checksum, ticks, total, collections });
    }
}

Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = RuntimeInformation.FrameworkDescription,
    os = RuntimeInformation.OSDescription,
    arch = RuntimeInformation.ProcessArchitecture.ToString(),
    tiered = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
    driver = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Program).Assembly.Location))),
    assembly = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Library).Assembly.Location))),
    input = Convert.ToHexString(SHA256.HashData(input)),
    frequency = Stopwatch.Frequency,
    processors = Environment.ProcessorCount,
    serverGc = System.Runtime.GCSettings.IsServerGC,
    checks, samples
}));
