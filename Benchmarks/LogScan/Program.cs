using Give.Bcl;
using System.Text.Json;
using Monad.Runtime;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("LogScan INPUT [--trace]");
    return 2;
}
try
{
    if (args.Length == 2 && args[1] != "--trace") throw new ArgumentException("Expected --trace.");
    using var input = File.OpenRead(args[0]);
    var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Http.Status",
        Records.NextBlock, Records.NextLine, Records.Status);
    using var trace = args.Length == 2 ? TraversalTrace.Begin() : null;
    long[] counts;
    if (trace != null)
    {
        // The traversal viewer expects a single stable origin for range offsets.
        if (input.Length > 32 << 20) throw new InvalidDataException("Trace input exceeds 32 MiB.");
        byte[] data = new byte[input.Length];
        input.ReadExactly(data);
        counts = Monad.Generated.RecordPipeline.Run(data, source, new RangeOptions(4, 1 << 20), default);
    }
    else
    {
        counts = LineReduction.RunAtOffsets(input, 3, (block, offset, token) =>
            Monad.Generated.RecordPipeline.Run(block, source with { ByteOrigin = offset }, new RangeOptions(1, 0), token), workers: 4);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { other = counts[0], client = counts[1],
        server = counts[2], trace = trace?.Snapshot() }));
    return 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
