// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Give.Streams;
using Monad.Compiler;
using Monad.MapExecution;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new ArgumentException("Supply an absolute path to an existing private scratch directory.");

int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception("Failed " + label);
    checks++;
}

void Reject<T>(Action action, string label, Func<T, bool>? predicate = null) where T : Exception
{
    try { action(); }
    catch (T e) when (predicate == null || predicate(e)) { checks++; return; }
    throw new Exception("Expected " + typeof(T).Name + " for " + label);
}

// Compile a separate, valid package for each incompatible host declaration.
// Reject it specifically during binding, before any stream is supplied.
foreach (var (decl, type, call) in new[] {
    ("read bytes PrefixByte()", "bytes", "PrefixByte()"),
    ("ordered channel(audit,post) bytes PrefixByte()", "bytes", "PrefixByte()"),
    ("ordered other bytes PrefixByte()", "bytes", "PrefixByte()"),
    ("ordered channel int PrefixByte()", "int", "PrefixByte()"),
    ("ordered channel bytes PrefixByte(int n)", "bytes", "PrefixByte(1)"),
    ("ordered channel bytes Open()", "bytes", "Open()")
})
{
    var source = $"namespace Transfer; {decl}; public {type} Next() {{ return {call}; }}" +
        " public int CopyFrame() { return 0; } public int Flush() { return 0; }";
    var app = new GivePackage([new(source, "Other.gv")],
        entries: ["Transfer.Next", "Transfer.CopyFrame", "Transfer.Flush"]).Model;
    Reject<InvalidDataException>(() => FramePump.Bind(app), decl,
        e => e.Message.Contains("Missing or incompatible 'host.Transfer.", StringComparison.Ordinal));
}

foreach (bool strict in new[] { false, true })
{
    FramePump.Result Copy(Stream from, Stream to, int frames = 2, int maximum = 3,
        bool flush = false, CancellationToken token = default) =>
        FramePump.Copy(from, to, frames, maximum, flush, strict, token);

    var trace = new List<string>();
    using var input = new Probe([0, 3, 65, 66, 67, 1, 90], trace, fragment: 1);
    using var output = new Probe(null, trace);
    Check(Copy(input, output, 0) == new FramePump.Result(0, 0, false) && trace.Count == 0, "zero demand");
    Check(Copy(input, output, flush: true) == new FramePump.Result(2, 3, false), "bounded copy");
    Check(string.Join(",", trace) == "r1,w1,r1,r3,r2,r1,w4,f", "read/write order");
    Check(input.Consumed == 5 && output.Bytes.SequenceEqual(new byte[] { 0, 3, 65, 66, 67 }), "boundary");
    trace.Clear();
    Check(Copy(input, output) == new FramePump.Result(1, 1, true), "resume + EOF");
    Check(string.Join(",", trace) == "r1,r1,w2,r1" && input.CanRead && output.CanWrite, "no implicit flush/close");
    Check(output.Bytes.SequenceEqual(input.Bytes), "resume bytes");
    trace.Clear();
    Check(Copy(input, output, maximum: 0) == new FramePump.Result(0, 0, true) &&
        trace.SequenceEqual(new[] { "r1" }), "EOF only");
    trace.Clear();
    using var empty = new Probe([0], trace);
    Check(Copy(empty, output, maximum: 0) == new FramePump.Result(1, 0, true) &&
        string.Join(",", trace) == "r1,w1,r1", "empty frame");
    trace.Clear();
    Check(Copy(empty, output, frames: 0, flush: true) == new FramePump.Result(0, 0, false) &&
        trace.SequenceEqual(new[] { "f" }), "explicit flush only");

    trace.Clear();
    Reject<ArgumentOutOfRangeException>(() => Copy(input, output, -1), "negative frame quota");
    Reject<ArgumentOutOfRangeException>(() => Copy(input, output, FramePump.MaxFrames + 1), "frame quota");
    Reject<ArgumentOutOfRangeException>(() => Copy(input, output, maximum: -1), "negative byte quota");
    Reject<ArgumentOutOfRangeException>(() => Copy(input, output, maximum: FramePump.MaxPayload + 1), "byte quota");
    Reject<ArgumentException>(() => Copy(input, input), "alias");
    Reject<ArgumentException>(() => Copy(output, input), "wrong direction");
    Reject<ArgumentException>(() => Copy(input, empty), "unwritable output");
    Reject<OperationCanceledException>(() => Copy(input, output, token: new(true)), "pre-cancel");
    Check(trace.Count == 0, "rejected before I/O");

    foreach (var (bytes, consumed) in new (byte[], int)[] {
        ([128], 1), ([128, 0], 2), ([255, 255, 255, 255, 16], 5),
        ([128, 128, 128, 128, 128, 0], 5), ([4, 1, 2, 3, 4], 1), ([255, 255, 255, 255, 15], 5)
    })
    {
        trace.Clear();
        using var source = new Probe(bytes, trace);
        using var target = new Probe(null, trace);
        Reject<Exception>(() => Copy(source, target, flush: true), "invalid prefix",
            e => ScalarRunner.Classify(e) == ScalarFailure.Contract);
        Check(source.Consumed == consumed && trace.All(s => s == "r1"), "no payload, write or flush");
    }

    trace.Clear();
    foreach (int wrong in new[] { -1, 2 })
    {
        using var broken = new BadReader(wrong);
        using var target = new Probe(null, trace);
        Reject<IOException>(() => Copy(broken, target, flush: true), "invalid count",
            e => e.Message == "Invalid stream read count.");
        Check(trace.Count == 0, "no write after invalid count");
    }

    using var partial = new Probe([1, 99, 3, 4], trace);
    using var sink = new Probe(null, trace);
    Reject<EndOfStreamException>(() => Copy(partial, sink, flush: true), "short payload");
    Check(sink.Bytes.SequenceEqual(new byte[] { 1, 99 }) &&
        string.Join(",", trace) == "r1,r1,w2,r1,r3,r2", "only earlier frames committed");

    foreach (string phase in new[] { "r3", "w4", "f" })
    foreach (bool cancel in new[] { false, true })
    {
        trace.Clear();
        using var cancellation = new CancellationTokenSource();
        void After(string op)
        {
            if (op != phase) return;
            if (cancel) cancellation.Cancel();
            else throw new IOException("transport " + phase);
        }
        using var source = new Probe([3, 1, 2, 3, 0], trace, 1, After);
        using var target = new Probe(null, trace, after: After);
        void Run() => Copy(source, target, phase == "f" ? 1 : 2, flush: true, token: cancellation.Token);
        if (cancel) Reject<OperationCanceledException>(Run, phase);
        else Reject<IOException>(Run, phase, e => e.Message == "transport " + phase);
        Check(trace.Last() == phase && source.Consumed == (phase == "r3" ? 2 : 4)
            && target.Bytes.Length == (phase == "r3" ? 0 : 4), "stop at " + phase);
        Check(source.CanRead && target.CanWrite, "caller still owns handles");
    }

    // Independent wire fixtures at one-, two- and three-octet boundaries.
    foreach (var (size, header) in new (int, byte[])[] {
        (127, [127]), (128, [128, 1]), (16384, [128, 128, 1]), (FramePump.MaxPayload, [253, 255, 63])
    })
    {
        trace.Clear();
        var wire = header.Concat(Enumerable.Range(0, size).Select(i => (byte)(i & 255))).ToArray();
        using var source = new Probe(wire, trace, fragment: 997);
        using var target = new Probe(null, trace);
        Check(Copy(source, target, FramePump.MaxFrames, size) == new FramePump.Result(1, size, true)
            && target.Bytes.SequenceEqual(wire), "wire round trip " + size);
        Check(trace.All(op => int.Parse(op.AsSpan(1)) is > 0 and <= 16384), "positive bounded operations");
        Check(trace.Count(op => op.StartsWith('w')) == (wire.Length + 16383) / 16384, "write blocks");
    }

    // A canceled block write is visible, with no second block or next header.
    trace.Clear();
    using (var stop = new CancellationTokenSource())
    {
        byte[] wire = [128, 128, 1, .. new byte[16384], 0];
        using var source = new Probe(wire, trace);
        using var target = new Probe(null, trace, after: _ => stop.Cancel());
        Reject<OperationCanceledException>(() => Copy(source, target, 2, 16384, true, stop.Token), "cancel block");
        Check(source.Consumed == wire.Length - 1 && target.Bytes.SequenceEqual(wire.Take(16384)) &&
            trace.Last() == "w16384", "partial output retained");
    }

    string dir = Path.Combine(args[0], "give-stream-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        using var from = new FileStream(Path.Combine(dir, "from"), FileMode.CreateNew, FileAccess.ReadWrite);
        using var to = new FileStream(Path.Combine(dir, "to"), FileMode.CreateNew, FileAccess.ReadWrite);
        byte[] wire = [2, 0, 255, 0, 1, 42];
        from.Write(wire);
        from.Position = 0;
        Check(Copy(from, to, 2, flush: true) == new FramePump.Result(2, 2, false) &&
            from.Position == 4 && to.Position == 4, "file checkpoint");
        Check(Copy(from, to, 2, flush: true) == new FramePump.Result(1, 1, true), "file EOF");
        to.Position = 0;
        byte[] actual = new byte[wire.Length];
        to.ReadExactly(actual);
        Check(actual.SequenceEqual(wire) && to.ReadByte() == -1 && from.CanRead && to.CanWrite, "file bytes");
    }
    finally { Directory.Delete(dir, recursive: true); }
}
Console.WriteLine($"Streams passed {checks} checks across ordinary and fully checked execution.");

sealed class Probe(byte[]? bytes, List<string> trace, int fragment = int.MaxValue,
    Action<string>? after = null) : Stream
{
    private readonly MemoryStream data = bytes == null ? new() : new(bytes, writable: false);
    public byte[] Bytes => data.ToArray();
    public long Consumed => data.Position;
    public override bool CanRead => bytes != null && data.CanRead;
    public override bool CanWrite => bytes == null && data.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (!CanRead || count <= 0) throw new InvalidOperationException();
        var n = data.Read(buffer, offset, Math.Min(fragment, count));
        Report("r" + count);
        return n;
    }
    public override void Write(byte[] buffer, int offset, int count)
    {
        if (!CanWrite || count <= 0) throw new InvalidOperationException();
        data.Write(buffer, offset, count);
        Report("w" + count);
    }
    public override void Flush() => Report("f");
    private void Report(string op) { trace.Add(op); after?.Invoke(op); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) data.Dispose();
        base.Dispose(disposing);
    }
}

sealed class BadReader(int result) : MemoryStream
{
    public override int Read(byte[] buffer, int offset, int count) => result;
}
