using System.Diagnostics;
using System.Text.Json;
using Give.Bcl;
using Monad.Generated;
using Monad.Runtime;

// No video-specific constants or pixel loops. The compiled program chooses
// width, predicates, arithmetic, output order and demand.
if (args is ["scan", var file])
{
    using var stream = File.OpenRead(file);
    var source = new SegmentSource(Segments.Contract, (width, visit, ct) =>
        Segments.Visit(stream, width, visit, ct));
    Console.WriteLine(JsonSerializer.Serialize(SegmentPipeline.Run(source, default)));
    return;
}
if (args is not ["kernel", var path]) throw new ArgumentException("Expected scan|kernel FILE");
byte[] bytes = File.ReadAllBytes(path);
var binding = new SegmentSource(Segments.Contract, (width, visit, ct) =>
    Segments.Visit(bytes, width, visit, ct));
var samples = new List<object>();
for (int round = -2; round < 6; round++)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    var pairs = SegmentPipeline.Run(binding, default);
    long ticks = Stopwatch.GetTimestamp() - start;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    samples.Add(new { round, ticks, allocated, pairs });
}
Console.WriteLine(JsonSerializer.Serialize(new { frequency = Stopwatch.Frequency, samples }));
