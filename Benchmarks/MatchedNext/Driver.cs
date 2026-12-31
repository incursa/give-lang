using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Monad.Runtime;
using Give.Bcl;

var data = File.ReadAllBytes(args[1]);
int queries = int.Parse(args[3]);
bool check = queries == 0;
bool give = args[0] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() };
var query = new Query(give, data, args[2], check);
Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}|{Stopwatch.Frequency}");
long start = Stopwatch.GetTimestamp();
var expected = query.Run();
long elapsed = Stopwatch.GetTimestamp() - start;
Console.WriteLine($"{elapsed}|{expected.Wire()}");
Console.WriteLine(string.Join(',', query.Trace ?? []));
if (!check)
{
    if (expected.Error != "ok") throw new InvalidDataException(expected.Error);
    for (int batch = 0; batch < 12; batch++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long begin = Stopwatch.GetTimestamp();
        for (int i = 0; i < queries; i++)
            if (query.Run() != expected) throw new InvalidDataException("Changed work or output");
        long ticks = Stopwatch.GetTimestamp() - begin;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{ticks}|{bytes}|{queries}");
    }
}
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));

record struct Observation(string Error, long Items, long Bytes, long Calls, long Outputs,
                          long Value, long Extra, ulong Digest)
{
    public string Wire() => $"{Error}|{Items}|{Bytes}|{Calls}|{Outputs}|{Value}|{Extra}|{Digest}";
}

sealed class Query
{
    public List<string>? Trace { get; }
    private Observation work;
#if Http || Settlement
    private readonly byte[] data;
    private readonly RecordSource source;
    private readonly RangeOptions options = new(1, 0);
    private readonly Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]> reduce;
#if Http
    private const string Codec = "Http.Status";
#else
    private const string Codec = "Numbers.Int32";
#endif
    public Query(bool give, byte[] input, string control, bool check)
    {
        data = input;
        source = new("Lines.NextBlock", "Lines.NextLine", 1, Codec, Records.NextBlock, Records.NextLine, Decode);
        reduce = give ? Monad.Generated.RecordPipeline.Run : Reference;
    }

    private int Decode(ReadOnlySpan<byte> line)
    {
        work.Items++;
        work.Bytes += line.Length;
#if Http
        return Records.Status(line);
#else
        return Records.Int32(line);
#endif
    }

    private static long[] Reference(byte[] input, RecordSource source, RangeOptions options, CancellationToken token)
    {
#if Http
        var totals = new long[3];
#else
        var totals = new long[1];
        int remaining = 256;
#endif
        ArgumentNullException.ThrowIfNull(source);
        using var cursor = source.Open(input, options, token, "Lines.NextBlock", "Lines.NextLine", 1, Codec);
#if Http
        while (cursor.Read(out int status))
        {
            int index = status < 400 ? 0 : status < 500 ? 1 : 2;
            if ((uint)index >= 3) throw new InvalidDataException("Histogram index out of range.");
            totals[index] = checked(totals[index] + 1);
        }
#else
        while (remaining > 0 && cursor.Read(out int value))
        {
            if (value <= 0) continue;
            int charge = checked(value * 17 + 5);
            remaining--;
            totals[0] = checked(totals[0] + charge);
        }
#endif
        return totals;
    }

    private void Execute()
    {
        var totals = reduce(data, source, options, default);
#if Http
        if (totals.Length != 3) throw new Exception("Invalid bins");
        (work.Outputs, work.Value, work.Extra) = (totals[0], totals[1], totals[2]);
#else
        if (totals.Length != 1) throw new Exception("Invalid total");
        work.Value = totals[0];
#endif
    }
#elif Alerts
    private sealed class Limited(byte[] input) : MemoryStream(input, writable: false)
    {
        public int Calls;
        public override int Read(Span<byte> buffer)
        {
            Calls++;
            return base.Read(buffer[..Math.Min(buffer.Length, 17)]);
        }
    }
    private readonly Limited stream;
    private readonly SegmentSource source;
    private readonly bool failSink;
    private readonly Func<SegmentSource, CancellationToken, Action<long, long>, int> visit;
    private readonly Action<long, long> sink;

    public Query(bool give, byte[] input, string control, bool check)
    {
        Trace = check ? [] : null;
        failSink = control == "sink";
        stream = new(input);
        source = new(Packets.Contract, (width, callback, token) =>
            Packets.Visit(stream, width, (body, index) =>
            {
                if (index != work.Items++) throw new Exception("Bad provider order");
                return callback(body, index);
            }, token));
        visit = give ? Monad.Generated.SegmentPipeline.Visit : Reference;
        sink = Publish;
    }

    private static int Reference(SegmentSource source, CancellationToken token, Action<long, long> publish)
        => new SegmentRules(Packets.Contract, 256, 4, 32, false, 128, static b => b >= 224 ? 1 : 0,
            [static n => n >= 5 ? 1 : 0, static n => checked(n * 3)], 1u).Visit(source, token, publish);

    private void Publish(long index, long value)
    {
        if (failSink && work.Outputs == 2) throw new InvalidDataException("sink");
        Trace?.Add($"{index}:{value}");
        Fold((ulong)index);
        Fold((ulong)value);
        work.Outputs++;
    }

    private void Execute()
    {
        stream.Position = stream.Calls = 0;
        try
        {
            if (visit(source, default, sink) != work.Outputs) throw new Exception("Missing output");
        }
        finally { work.Bytes = stream.Position; work.Calls = stream.Calls; }
    }
#elif Dispatch
    private readonly byte[][] rows;
    private readonly string fault;
    private readonly byte[] history = new byte[16];
    private readonly StreamOptions options = new(1, 16, 4096, 256, 1 << 20);
    private readonly BufferOperation project, transform;
    private readonly BufferDecision decide;
    private readonly BufferCommit commit;
    private delegate StreamReport DispatchStream(IEnumerable<byte[]> items, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform, BufferCommit commit,
        CancellationToken token);
    private readonly DispatchStream run;

    public Query(bool give, byte[] input, string control, bool check)
    {
        Trace = check ? [] : null;
        fault = control;
        rows = input.Chunk(256).ToArray();
        project = new(8, 0, 1, Project);
        transform = new(0, 1, 1, Copy);
        decide = Decide;
        commit = Commit;
        run = give ? Ops.Latency.RouteStream : Reference;
    }

    private static StreamReport Reference(IEnumerable<byte[]> rows, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform, BufferCommit commit,
        CancellationToken token) =>
        OrderedStream.Execute(rows, options, project, decide, transform, commit, static x => x != 0 ? 1 : 0, token);

    private int Project(ReadOnlySpan<byte> item, Span<byte> summary)
    {
        work.Items++;
        item[..8].CopyTo(summary);
        return 8;
    }

    private int Decide(ReadOnlySpan<byte> summary)
    {
        if (++work.Calls == 21 && fault == "decision") throw new InvalidDataException("decision");
        int key = summary[4];
        int changed = summary[5] ^ history[key];
        history[key] = summary[5];
        return changed;
    }

    private int Copy(ReadOnlySpan<byte> item, Span<byte> destination)
    {
        work.Extra++;
        item.CopyTo(destination);
        return item.Length;
    }

    private int Commit(int tag, ReadOnlySpan<byte> payload)
    {
        if (work.Outputs == 20 && fault == "commit") throw new InvalidDataException("commit");
        int id = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (id != work.Outputs || payload.Length != (tag == 0 ? 8 : 256)) throw new Exception("Bad receipt");
        int receipt = id * 2 + tag;
        Trace?.Add($"{tag}:{receipt}");
        Fold((ulong)tag);
        foreach (byte b in payload) Fold(b);
        work.Outputs++;
        work.Bytes += payload.Length;
        work.Value = receipt;
        return receipt;
    }

    private void Execute()
    {
        Array.Clear(history);
        var report = run(rows, options, project, decide, transform, commit, default);
        if (report.Count != work.Outputs || report.Transformed != work.Extra ||
            report.Windows != (rows.Length + 15) / 16 || (report.LastReceipt ?? 0) != work.Value)
            throw new Exception("Unexpected dispatch report");
    }
#endif

    private void Fold(ulong value) => work.Digest = unchecked((work.Digest ^ value) * 1099511628211UL);

    public Observation Run()
    {
        work = new("ok", 0, 0, 0, 0, 0, 0, 14695981039346656037UL);
        try { Execute(); }
        catch (InvalidDataException ex) { work.Error = ex.Message; }
        catch (OverflowException) { work.Error = "overflow"; }
        return work;
    }
}
