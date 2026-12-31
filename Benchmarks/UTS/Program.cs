using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Uts;

using var process = Process.GetCurrentProcess();
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

Sample Run(Tree tree, Engine engine, int workers, int cutoff)
{
    var cpu = process.TotalProcessorTime;
    int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
    long before = GC.GetTotalAllocatedBytes(true);
    long start = Stopwatch.GetTimestamp();
    Worker[] team = new Search(tree, engine, workers, cutoff).Run();
    Stats total = team.Aggregate(default(Stats), (s, w) => s.Add(w.Result));
    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long allocated = GC.GetTotalAllocatedBytes(true) - before;
    double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
    total.Verify(tree);
    return new Sample(tree.ToString(), engine.ToString(), workers, cutoff, total, team, ms, cpuMs,
        allocated, [GC.CollectionCount(0) - gc0, GC.CollectionCount(1) - gc1, GC.CollectionCount(2) - gc2]);
}

if (args is ["--once", "T1" or "T3", "CSharp" or "MonadCil", var count, var batch]
    && int.TryParse(count, out int p) && p is >= 1 and <= 8
    && int.TryParse(batch, out int k) && k is >= 0 and <= 4130071)
{
    var sample = Run(Enum.Parse<Tree>(args[1]), Enum.Parse<Engine>(args[2]), p, k);
    Console.WriteLine(JsonSerializer.Serialize(sample, json));
    return 0;
}

if (args is ["--check"])
{
    await Task.Run(() => Checks.Verify(Run)).WaitAsync(TimeSpan.FromMinutes(3));
    Console.WriteLine("""{"ok":true}""");
    return 0;
}

int repeats = 3;
if (args.Length > 0 && !(args is ["--repeat", var n] && int.TryParse(n, out repeats) && repeats is >= 1 and <= 50))
{
    Console.Error.WriteLine("Usage: [--repeat 1..50 | --check | --once T1|T3 CSharp|MonadCil workers(1..8) cutoff(0..4130071)]");
    return 2;
}

var samples = new List<Sample>();
var cases = (from tree in Enum.GetValues<Tree>()
             from policy in new[] { (1, 0), (2, 0), (2, 1), (2, 256), (2, 65536) }
             from engine in Enum.GetValues<Engine>()
             select (tree, engine, policy)).ToArray();

for (int round = 0; round <= repeats; round++)
{
    foreach (var (tree, engine, (workers, cutoff)) in cases)
    {
        var sample = Run(tree, engine, workers, cutoff);
        if (round > 0) samples.Add(sample);
    }
    Array.Reverse(cases);
}

static string Digest(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
Console.WriteLine(JsonSerializer.Serialize(new
{
    benchmark = "UTS 2.1", track = "A", warmups = 1, repeats,
    reference = "10.5281/zenodo.7328332", sourceBase = "9b6188d",
    command = $"sh Benchmarks/UTS/run.sh --repeat {repeats}",
    runtime = RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription,
    architecture = RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount,
    tieredCompilation = AppContext.GetData("System.Runtime.TieredCompilation"),
    processPeakWorkingSetBytes = process.PeakWorkingSet64 is > 0 and var peak ? peak : (long?)null,
    hostSha256 = Digest(typeof(Search).Assembly.Location), rulesSha256 = Digest(typeof(Branches).Assembly.Location),
    samples
}, json));
return 0;

internal sealed record Sample(string Tree, string Engine, int Workers, int Cutoff, Stats Result,
    Worker[] Team, double WallMs, double CpuMs, long AllocatedBytes, int[] Collections)
{
    public double NodesPerSecond => Result.Nodes * 1000.0 / WallMs;
    public double MaxOverMeanNodes => Team.Max(w => w.Result.Nodes) * (double)Workers / Result.Nodes;
    public int Hashes => Result.Nodes;
    public int BranchCalls => Result.Nodes;
    public int WorkerThreadsCreated => Workers - 1;
    public double TotalWaitMs => Team.Sum(w => w.WaitMs);
    public int Batches => Team.Sum(w => w.Batches);
    public int SkippedInverseCdf => Team.Sum(w => w.AtDepthLimit);
    public int Transfers => Team.Sum(w => w.Transfers);
    public int TransferredNodes => Team.Sum(w => w.Sent);
}
