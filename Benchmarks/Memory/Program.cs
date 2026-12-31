using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MemoryBench;

bool check = args is ["--check"];
if (!check && args.Length != 0) throw new ArgumentException("Use run.sh [--check].");

#if ADAPTIVE
// Keep the original single-worker trial allocation counters comparable.
using var one = Monad.Runtime.CpuExecution.Limit(1);
const string emitter = "adaptive";
#else
const string emitter = "inline";
#endif
Checks.Run();
var source = Kernels.Bytes(Manifest.Length);
var expected = Manifest.Expected(source);
// Reproduced independently using Python integers, explicit 32-bit masks
// and hashlib.sha256 over the concatenated records.
var sourceHash = Convert.ToHexString(SHA256.HashData(source));
var manifestHash = Convert.ToHexString(expected);
if (sourceHash != "4A0310C9B041E0C89037A8B28EFCA708203E2BA498823242F0507CF5CF3F772B" ||
    manifestHash != "1ED0E37A3C24E40280A7B3700E1003BCF2DF6FD485FF09FDB863ACB841ECF39C")
    throw new InvalidDataException("Synthetic fixture or manifest oracle changed.");
var cases = Kernels.Cases(source, expected).ToArray();
const int repeats = 7;
using var process = Process.GetCurrentProcess();
var results = cases.ToDictionary(c => c, _ => new List<Sample>(repeats));
foreach (var c in cases)
{
    if (c.Run() != c.Expected) throw new InvalidDataException($"{c.Group}/{c.Variant} failed.");
    if (!check) Measure(c, process);
}
if (!check)
{
    // Interleave variants and reverse direction to reduce fixed order bias.
    for (int r = 0; r < repeats; r++)
        for (int j = 0; j < cases.Length; j++)
        {
            var c = cases[r % 2 == 0 ? j : cases.Length - j - 1];
            results[c].Add(Measure(c, process));
        }
}
var retention = new[] { Checks.Retention(false), Checks.Retention(true) };
var sharing = Sharing.Probe(check);
object? adaptive = null;
#if ADAPTIVE
if (Environment.ProcessorCount >= 2) adaptive = Adaptive.Probe(cases, check);
#endif
var report = new
{
    schema = "memory-v1", ok = true, mode = check ? "check" : "measure",
    environment = new
    {
        runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
        arch = RuntimeInformation.ProcessArchitecture.ToString(), processors = Environment.ProcessorCount,
        serverGc = GCSettings.IsServerGC, tiered = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
        hz = Stopwatch.Frequency, peakWorkingSetBytes = process.PeakWorkingSet64 > 0 ? process.PeakWorkingSet64 : (long?)null, trialWorkers = 1,
        sdk = Environment.GetEnvironmentVariable("MEMORY_SDK"),
        rulesSha256 = Hash(typeof(Rules).Assembly.Location), runtimeSha256 = Hash(typeof(Monad.Runtime.Library).Assembly.Location),
        benchmarkSha256 = Hash(typeof(Trial).Assembly.Location)
    },
    sourceSha256 = sourceHash, manifestSha256 = manifestHash,
    inputBytes = source.Length, chunks = Manifest.Chunks, included = Manifest.Included,
    emitter, retention, sharing, adaptive,
    trials = cases.Select(c => new
    {
        c.Track, c.Group, c.Variant, c.Iterations, expectedU32 = unchecked((uint)c.Expected),
        c.Calls, c.Skips, c.SnapshotBytes, c.HostCopyBytes,
        medianNs = check ? (double?)null : results[c].OrderBy(s => s.NsPerOp).ElementAt(repeats / 2).NsPerOp,
        medianBytes = check ? (double?)null : results[c].OrderBy(s => s.BytesPerOp).ElementAt(repeats / 2).BytesPerOp,
        samples = results[c]
    })
};
Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

static Sample Measure(Trial trial, Process process)
{
    int n = trial.Iterations;
    var run = trial.Run;
    long checksum = 0;
    var cpu = process.TotalProcessorTime;
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long startBytes = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int i = 0; i < n; i++) checksum += run();
    long ticks = Stopwatch.GetTimestamp() - start;
    long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
    if (checksum != (long)n * trial.Expected) throw new InvalidDataException($"Incorrect {trial.Group}/{trial.Variant}.");
    return new Sample(ticks, (process.TotalProcessorTime - cpu).Ticks, bytes, GC.CollectionCount(0) - g0,
        GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2, checksum, ticks * 1e9 / Stopwatch.Frequency / n, (double)bytes / n);
}

internal record Sample(long ElapsedTicks, long Cpu100ns, long AllocatedBytes, int Gen0, int Gen1, int Gen2,
    long Checksum, double NsPerOp, double BytesPerOp);
