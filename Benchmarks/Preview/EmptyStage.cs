using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Give.Bcl;
using Monad.Computation;
using Monad.Library;
using Monad.Runtime;

const int Count = 65536;
byte[] document = File.ReadAllBytes(args.Single());
var plan = PipelinePlan.Read(document);
if (plan.Take != null || plan.Bins != 1 || plan.Reduction != "sum" || Environment.ProcessorCount != 1)
    throw new InvalidDataException("Expected the full single-worker sum.");
byte[] image = Cil.EmitPipeline(plan);
var execute = Assembly.Load(image).GetType("Monad.Generated.RecordPipeline")!
    .GetMethod("Run")!.CreateDelegate<Execute>();
var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Numbers.Int32",
    Records.NextBlock, Records.NextLine, Records.Int32);
var options = new RangeOptions(1, 0);
byte[] empty = [];
var control = source with { Decode = _ => throw new InvalidDataException("Decoded an empty input.") };
if (execute(empty, control, options, default) is not [0])
    throw new InvalidDataException("Empty reduction control failed.");

var batches = new List<object>();
for (int i = -4; i < 9; i++)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int n = 0; n < Count; n++)
        if (execute(empty, source, options, default) is not [0])
            throw new InvalidDataException("Wrong empty reduction.");
    long elapsed = Stopwatch.GetTimestamp() - start;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    batches.Add(new { index = i, elapsed, allocated });
}

static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = Environment.Version.ToString(), frequency = Stopwatch.Frequency, count = Count,
    plan = Digest(document), image = Digest(image), batches
}));

internal delegate long[] Execute(byte[] input, RecordSource source, RangeOptions options, CancellationToken token);
