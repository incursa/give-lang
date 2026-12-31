using System.Security.Cryptography;
using System.Text.Json;
using SchedulerChecks;

if (args.Length is < 1 or > 2) throw new ArgumentException("Expected SKEW_PLAN [TASKBENCH_PLANS]");
var sources = new[] { "Benchmarks/Scheduler/CpuPlan.cs", "Benchmarks/Scheduler/Workloads.cs",
    "Experiments/Computation/Plan.cs", "Experiments/Computation/PlanDocument.cs" }
    .Concat(Directory.EnumerateFiles("Benchmarks/SchedulerChecks", "*.cs")).Order(StringComparer.Ordinal);
var evidence = new
{
    schema = "monad.scheduler.correctness.v1",
    ok = true,
    snapshotBase = "9b6188d",
    sourceSha256 = sources.ToDictionary(p => p, p => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)))),
    command = "sh Benchmarks/SchedulerChecks/run.sh" + (args.Length == 2 ? " --taskbench" : ""),
    utc = DateTimeOffset.UtcNow,
    sdk = Environment.GetEnvironmentVariable("SCHEDULER_CHECK_SDK"),
    dotnet = Environment.Version.ToString(),
    processors = Environment.ProcessorCount,
    workerBudgets = new[] { 1, 2 },
    exploratory = true,
    matched = new { track = "A", workload = "host uint32 xorshift pair", seeds = new[] {123456789, 987654321},
        rows = Cases.Matched() },
    application = new { track = "B", workload = "synthetic CPU skew plan from Scheduler --plan", rows = Cases.Skew(args[0]) },
    synthetic = new { seed = 170019, dags = Cases.Graphs(), cancellation = Cases.Cancellation(),
        inFlight = Cases.Drain(), rejected = Cases.Negatives() },
    taskBench = args.Length == 2 ? new
    {
        upstream = "https://github.com/StanfordLegion/task-bench",
        revision = "36aa7770655213789a1e46104397a42d0b0bbba8",
        coverage = "Task Bench topology; synthetic handle callbacks, no upstream kernel or timings",
        rows = TaskShapes.Check(args[1])
    } : null,
    limits = "Correctness checks only. Pure DAGs, logical worker budgets, no affinity, no source compiler or throughput claims."
};
Console.WriteLine(JsonSerializer.Serialize(evidence, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
