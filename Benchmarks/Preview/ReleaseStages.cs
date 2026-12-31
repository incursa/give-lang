using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Give.Bcl;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

const int Count = 65536;
if (args is not [var folder, var trial] || Environment.ProcessorCount != 1)
    throw new InvalidOperationException("Expected a plan folder, trial and one processor.");
int offset = int.Parse(trial);
var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Numbers.Int32",
    Records.NextBlock, Records.NextLine, Records.Int32);
var options = new RangeOptions(1, 0);
var control = source with { Decode = _ => throw new InvalidDataException("Empty reduction attempted a decode.") };
byte[] empty = [];
var plans = new List<object>();
var cases = new List<(string Mode, string Engine, Execute Run)>();
foreach (string mode in new[] { "full", "take10" })
{
    byte[] document = File.ReadAllBytes(Path.Combine(folder, mode + ".json"));
    var plan = PipelinePlan.Read(document);
    if (plan.Take != (mode == "full" ? (int?)null : 10) || plan.Bins != 1 || plan.Reduction != "sum")
        throw new InvalidDataException("Expected the original sums.");
    byte[] image = Cil.EmitPipeline(plan);
    var emitted = Assembly.Load(image).GetType("Monad.Generated.RecordPipeline")!
        .GetMethod("Run")!.CreateDelegate<Execute>();
    plans.Add(new { mode, plan = Digest(document), image = Digest(image) });
    cases.Add((mode, "interpreter", (bytes, binding, range, token) =>
        PipelineRunner.Run(plan, bytes, binding, range, token)));
    cases.Add((mode, "cil", emitted));
}
foreach (var item in cases)
    if (item.Run(empty, control, options, default) is not [0])
        throw new InvalidDataException("Wrong empty control.");

var batches = new List<object>();
for (int i = -4; i < 9; i++)
for (int j = 0; j < cases.Count; j++)
{
    var (mode, engine, run) = cases[((i + offset) & 1) == 0 ? j : cases.Count - 1 - j];
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int n = 0; n < Count; n++)
        if (run(empty, source, options, default) is not [0])
            throw new InvalidDataException("Wrong empty reduction.");
    long elapsed = Stopwatch.GetTimestamp() - start;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    batches.Add(new { index = i, mode, engine, elapsed, allocated });
}

static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = Environment.Version.ToString(), frequency = Stopwatch.Frequency, count = Count,
    plans, batches
}));

internal delegate long[] Execute(byte[] input, RecordSource source, RangeOptions options, CancellationToken token);
