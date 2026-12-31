using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Give.Bcl;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

if (args is not [var directory])
{
    Console.Error.WriteLine("Usage: StageProbe JQ_EVIDENCE_DIRECTORY");
    return 2;
}

const int Warmups = 4, Pairs = 6;
var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Numbers.Int32",
    Records.NextBlock, Records.NextLine, Records.Int32);
var options = new RangeOptions(1, 0);

try
{
    byte[] manifest = File.ReadAllBytes(Path.Combine(directory, "evidence.json"));
    using var document = JsonDocument.Parse(manifest, new JsonDocumentOptions { AllowDuplicateProperties = false });
    var evidence = document.RootElement;
    Require(evidence.GetProperty("schema").GetString() == "give.jq.v1" &&
        evidence.GetProperty("generated").GetBoolean() && !evidence.GetProperty("jq_only").GetBoolean() &&
        evidence.GetProperty("workers").GetInt32() == 1, "Expected paired Give and jq evidence");

    var rows = evidence.GetProperty("empty_controls").EnumerateArray()
        .Concat(evidence.GetProperty("cases").EnumerateArray()).ToArray();
    var workloads = new[] { (0, 0), (4096, 1), (4096, 90), (262144, 1), (262144, 90) };
    Require(rows.Length == workloads.Length * 2, "Incomplete or extra cases");
    var results = new List<object>();
    int faultControls = 0;
    var probes = new List<Action>();
    var inputs = new Dictionary<(int, int), byte[]>();
    string[]? stages = null;
    foreach (string mode in new[] { "full", "take10" })
    {
        var planHash = evidence.GetProperty("plans").GetProperty(mode).GetString();
        var planBytes = CheckedFile(mode + ".json", planHash);
        var plan = PipelinePlan.Read(planBytes);
        Require(plan.Take == (mode == "full" ? null : 10) &&
            plan.Reduction == "sum" && plan.Bins == 1 &&
            plan.Stages.Select(s => s.Kind).SequenceEqual(["filter", "map", "filter", "map"]),
            "Unexpected jq pipeline");
        var bodies = plan.Stages.Select(s => s.Body.Write()).ToArray();
        stages ??= bodies;
        Require(stages.SequenceEqual(bodies), "Full and prefix stage bodies differ");
        var emitted = Assembly.Load(Cil.EmitPipeline(plan)).GetType("Monad.Generated.RecordPipeline")!
            .GetMethod("Run")!.CreateDelegate<Execute>();
        Execute interpreter = (bytes, binding, range, token) => PipelineRunner.Run(plan, bytes, binding, range, token);
        // A malformed line belongs to the demanded prefix only before match ten.
        foreach (var engine in new[] { interpreter, emitted })
        foreach (int survivors in new[] { 9, 10 })
        {
            var fault = System.Text.Encoding.ASCII.GetBytes(string.Concat(
                Enumerable.Repeat("-1\n500000\n1\n", survivors)) + "@\n");
            bool dormant = plan.Take == survivors;
            try
            {
                var result = engine(fault, source, options, default);
                Require(dormant && result is [-70], "Wrong result before a malformed suffix");
            }
            catch (InvalidDataException e) when (!dormant && e.InnerException is InvalidDataException &&
                e.Message.StartsWith($"At byte {fault.Length - 2}:", StringComparison.Ordinal)) { }
            faultControls++;
        }

        foreach (var (count, rate) in workloads)
        {
            var row = rows.Single(r => r.GetProperty("mode").GetString() == mode &&
                r.GetProperty("rows").GetInt32() == count && r.GetProperty("target_percent").GetInt32() == rate);
            var hash = row.GetProperty("sha256").GetString();
            if (!inputs.TryGetValue((count, rate), out var data))
                inputs[(count, rate)] = data = CheckedFile($"rows-{count}-{rate}.jsonl", hash);
            Require(Sha(data) == hash, "Different bytes for full and prefix cases");
            var expected = row.GetProperty("logical");
            long sum = expected.GetProperty("sum").GetInt64();
            int needed = expected.GetProperty("rows_needed").GetInt32();
            Require(data.Length == row.GetProperty("bytes").GetInt32() && needed >= 0 && needed <= count &&
                expected.GetProperty("undemanded_rows").GetInt32() == count - needed &&
                (mode != "full" || needed == count), "Inconsistent input or demand");
            var samples = new List<Sample>();
            int interpretedCalls = Count(interpreter);
            int emittedCalls = Count(emitted);

            // Warm every workload before measurement. Both arms use this same array.
            for (int i = 0; i < Warmups; i++)
            {
                Check(interpreter(data, source, options, default));
                Check(emitted(data, source, options, default));
            }
            probes.Add(() =>
            {
                for (int pair = 0; pair < Pairs; pair++)
                {
                    if (pair % 2 == 0) Measure(interpreter, "interpreter", pair);
                    Measure(emitted, "cil", pair);
                    if (pair % 2 != 0) Measure(interpreter, "interpreter", pair);
                }
                Require(Sha(data) == hash, "Input mutated");
                results.Add(new
                {
                    mode, rows = count, targetPercent = rate, planSha256 = planHash, inputSha256 = hash, sum,
                    expectedCalls = needed, interpretedCalls, emittedCalls, samples,
                    medians = samples.GroupBy(s => s.Engine).ToDictionary(g => g.Key, g => new
                    {
                        wallNs = Median(g.Select(s => s.WallNs)),
                        allocatedBytes = Median(g.Select(s => (double)s.AllocatedBytes))
                    })
                });
            });

            void Check(long[] result) => Require(result is [var scalar] && scalar == sum, "Wrong reduction");

            int Count(Execute engine)
            {
                int calls = 0;
                var counted = source with { Decode = record => { calls++; return Records.Int32(record); } };
                Check(engine(data, counted, options, default));
                Require(calls == needed, "Decoder calls differ from logical demand");
                return calls;
            }

            void Measure(Execute engine, string name, int pair)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                var result = engine(data, source, options, default);
                long ticks = Stopwatch.GetTimestamp() - start;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(result);
                samples.Add(new(name, pair, ticks * 1e9 / Stopwatch.Frequency, allocated));
            }
        }
    }
    foreach (var probe in probes) probe();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        schema = "give.stage-probe.v1", scope = "warm stable-byte pipeline", evidenceSha256 = Sha(manifest),
        runtime = Environment.Version.ToString(), processors = Environment.ProcessorCount,
        workers = options.Workers, indexBytes = options.IndexBytes, warmups = Warmups,
        pairs = Pairs, frequency = Stopwatch.Frequency, faultControls,
        binaries = new[] { typeof(Execute), typeof(PipelinePlan), typeof(Cil), typeof(PipelineRunner),
            typeof(Records), typeof(RecordSource) }.Select(t => t.Assembly.Location)
            .ToDictionary(path => Path.GetFileName(path), path => Sha(File.ReadAllBytes(path))),
        cases = results
    }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or JsonException or InvalidOperationException
    or KeyNotFoundException or FormatException or ArithmeticException or ArgumentException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

byte[] CheckedFile(string name, string? hash)
{
    byte[] bytes = File.ReadAllBytes(Path.Combine(directory, name));
    Require(Sha(bytes) == hash, $"SHA-256 mismatch for {name}");
    return bytes;
}

static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static void Require(bool ok, string reason)
{
    if (!ok) throw new InvalidDataException(reason);
}

static double Median(IEnumerable<double> values)
{
    var v = values.Order().ToArray();
    return (v[(v.Length - 1) / 2] + v[v.Length / 2]) / 2;
}

internal delegate long[] Execute(byte[] input, RecordSource source, RangeOptions options, CancellationToken token);
internal sealed record Sample(string Engine, int Pair, double WallNs, long AllocatedBytes);
