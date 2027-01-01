// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

if (args is ["--writers"])
{
    PayloadWriterChecks.Run();
    WriterCilChecks.Run();
    Console.WriteLine("PASS generated CIL writers, including bounded loops and borrowed payloads");
    return;
}
if (args is ["--numeric"]) { NumericChecks.Run(); return; }
if (args is ["--records"])
{
    RecordCilChecks.Run();
    Console.WriteLine("PASS generated CIL record exports");
    return;
}
using var budget = CpuExecution.Limit(4);
var identity = new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
var parameter = MapPlan.Create(Plan.Create([identity], 1));
var range = new RangePlan("Bytes.Block", "Bytes.One", 1);
var provider = new RecordSource(range.Reset, range.Cut, 1, "Bytes.Value",
    (data, _) => Math.Min(data.Length, 4096), (_, _) => 1, record => record[0]);
var histogram = new PipelinePlan(range, provider.Decoder, null, parameter, "histogram", 256);
var unlimited = new PipelinePlan(range, provider.Decoder, null, parameter, "sum", 1);
var limited = new PipelinePlan(range, provider.Decoder, [new("map", parameter)], 1, "sum", 1);
Require(histogram.CanCombinePartitions(long.MaxValue) && unlimited.CanCombinePartitions(1L << 32) &&
    !unlimited.CanCombinePartitions((1L << 32) + 1) && !limited.CanCombinePartitions(1), "Reduction permissions");
if (args is ["--lines", var document, var path])
{
    var lines = PipelinePlan.Read(File.ReadAllBytes(document));
    var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, lines.Decode.Name,
        Give.Bcl.Records.NextBlock, Give.Bcl.Records.NextLine, lines.Decode.Name switch
        {
            "Http.Status" => Give.Bcl.Records.Status,
            "Numbers.Int32" => Give.Bcl.Records.Int32,
            _ => throw new InvalidDataException("Unknown decoder")
        });
    var input = File.ReadAllBytes(path);
    long[]? reference = null;
    foreach (var engine in Engines(lines))
    {
        var stable = engine(input, source, new(1, 0), default);
        reference ??= stable;
        Require(stable.SequenceEqual(reference), "Stable result mismatch");
        foreach (int workers in new[] { 1, 4 })
        {
            using var stream = new MemoryStream(input);
            var result = lines.Take.HasValue
                ? PipelineRunner.RunLines(lines, stream, source, workers)
                : LineReduction.Run(stream, lines.Bins, (block, token) =>
                    engine(block, source, new(1, 0), token), workers, 257);
            Require(result.SequenceEqual(reference), "Partitioned result mismatch");
        }
    }
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(reference));
    return;
}

SegmentChecks.Test();
var plan = PipelinePlan.Read(File.ReadAllBytes(args.Single()));
var bytes = new byte[100003];
new Random(2701).NextBytes(bytes);
int executions = 0, rejected = 0;

void Require(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

void Reject<T>(Action run) where T : Exception
{
    try { run(); }
    catch (T) { rejected++; return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

IEnumerable<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>> Engines(PipelinePlan p)
{
    var copy = PipelinePlan.Read(Encoding.UTF8.GetBytes(p.Write()));
    Require(copy.Write() == p.Write(), "Unstable document");
    yield return (input, source, options, token) => PipelineRunner.Run(copy, input, source, options, token);
    var assembly = Assembly.Load(Cil.EmitPipeline(copy));
    Require(!assembly.GetReferencedAssemblies().Any(n => n.Name is "Monad.Compiler" or "Monad.Computation"
        or "Monad.MapExecution" or "Monad.Library"), "Leaked build dependency");
    yield return assembly.GetType("Monad.Generated.RecordPipeline")!.GetMethod("Run")!
        .CreateDelegate<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>>();
}

foreach (var p in new[] { histogram, plan })
foreach (var run in Engines(p))
{
    foreach (int length in new[] { 0, 1, 4095, 4096, 4097, bytes.Length })
    foreach (int index in new[] { 0, 16384, 1 << 20 })
    foreach (int width in new[] { 1, 4 })
    {
        var input = bytes[..length];
        var seen = new List<byte>();
        var bound = provider with { Decode = record => { seen.Add(record[0]); return record[0]; } };
        var output = run(input, bound, new(width, index), default);
        Require(seen.SequenceEqual(input), "Out-of-order or repeated decode");
        if (p == histogram)
        {
            long[] expected = new long[256];
            foreach (var b in input) expected[b]++;
            Require(output.SequenceEqual(expected), "Histogram mismatch");
        }
        else
        {
            long sum = input.Where(x => x < 128).Sum(x => (long)unchecked(x + int.MaxValue));
            Require(output is [var actual] && actual == sum, "Filtered signed sum mismatch");
        }
        executions++;
    }

    var options = new RangeOptions(2);
    int calls = 0;
    var stop = provider with { NextRegion = (_, _) => ++calls, Decode = _ => ++calls };
    foreach (var invalid in new[] { stop with { Decoder = "Wrong.Decode" }, stop with { Cut = "Wrong.Cut" },
        stop with { Minimum = 2 }, stop with { Reset = "Wrong.Reset" }, stop with { Decode = null! } })
        Reject<InvalidDataException>(() => run(bytes, invalid, options, default));
    Reject<OperationCanceledException>(() => run([], stop, options, new(true)));
    Require(calls == 0, "Callbacks before preflight");

    foreach (bool cancel in new[] { false, true })
    {
        using var token = new CancellationTokenSource();
        using var trace = TraversalTrace.Begin();
        calls = 0;
        int Decode(ReadOnlySpan<byte> record)
        {
            if (++calls == 13)
            {
                if (cancel) token.Cancel();
                else throw new InvalidDataException("Bad record");
            }
            return record[0];
        }
        void Execute() => run(bytes, provider with { Decode = Decode }, options, token.Token);
        if (cancel) Reject<OperationCanceledException>(Execute);
        else Reject<InvalidDataException>(Execute);
        Require(calls == 13 && trace.Snapshot().Events.Count(e => e.Kind == "lease") == 1,
            "Unexpected callback after stop or missing index disposal");
    }
}

foreach (var run in Engines(new(range, provider.Decoder, null, parameter, "histogram", 2)))
foreach (int invalid in new[] { -1, 2, int.MaxValue })
    Reject<InvalidDataException>(() => run([0], provider with { Decode = _ => invalid }, new(1), default));

foreach (Action<JsonNode> change in new Action<JsonNode>[]
{
    x => x["schema"] = "unknown", x => x["range"]!["order"] = "any",
    x => x["reset"]!["failure"] = "abort", x => x["cut"]!["name"] = "Other.Cut",
    x => x["decode"]!["effect"] = "read", x => x["decode"]!["input"] = "int",
    x => x["decode"]!["ownership"] = "retained", x => x["decode"]!["cancellation"] = "none",
    x => x["decode"]!["failure"] = "ignore", x => x["decode"] = null,
    x => x["filter"]!["output"] = "bytes", x => x["map"]!["input"] = "bytes",
    x => x["bins"] = 2, x => x["bins"] = 0, x => x["reduction"] = "mean",
    x => x["unexpected"] = 5, x => x.AsObject().Remove("filter")
})
{
    var doc = JsonNode.Parse(plan.Write())!;
    change(doc);
    Reject<InvalidDataException>(() => PipelinePlan.Read(Encoding.UTF8.GetBytes(doc.ToJsonString())));
}
Reject<InvalidDataException>(() => new PipelinePlan(range, range.Reset, null, parameter, "sum", 1));
Reject<InvalidDataException>(() => new PipelinePlan(range, provider.Decoder, null, parameter, "histogram", 65537));
Reject<InvalidDataException>(() => new PipelinePlan(range, provider.Decoder,
    MapPlan.Unary("Host.Call", "int", "int"), parameter, "sum", 1));
Console.WriteLine($"PASS {executions} interpreter and emitted pipeline cases, {rejected} preflight, fault and cancellation controls");

PipelineAdversary.Test();
StageAdversary.Test();
CollectionAdversary.Test();
