using System.Text.Json;
using Give.Bcl;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

var plan = PipelinePlan.Read(File.ReadAllBytes(args[0]));
// No FileStream user-space read-ahead beneath the observation point.
// OS cache fills and speculative storage reads are outside this boundary.
using var file = new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
using var input = new CountedSource(file);
var provider = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Numbers.Int32",
    Records.NextBlock, Records.NextLine, input.Decode);
long? sum = null;
string? error = null;
try
{
    sum = PipelineRunner.RunLines(plan, input, provider, int.Parse(args[2])).Single();
}
catch (InvalidDataException ex) { error = ex.Message; }
Console.WriteLine(JsonSerializer.Serialize(new
{
    sum, error, input.reads, input.bytes, input.decoded, input.consumed, input.maxOutstanding,
    allocated = GC.GetTotalAllocatedBytes(precise: true), runtime = Environment.Version.ToString()
}));

internal sealed class CountedSource(Stream file) : Stream
{
    internal long reads, bytes, decoded, consumed, maxOutstanding;
    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = file.Read(buffer, offset, count);
        reads++;
        bytes += read;
        // Reading a new wave only starts after the previous wave joins.
        maxOutstanding = Math.Max(maxOutstanding, bytes - Interlocked.Read(ref consumed));
        return read;
    }

    internal int Decode(ReadOnlySpan<byte> row)
    {
        Interlocked.Increment(ref decoded);
        Interlocked.Add(ref consumed, row.Length);
        return Records.Int32(row);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
}
