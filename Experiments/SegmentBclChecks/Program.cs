// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Bcl;

const int maxWidth = 1 << 20;
Require(Segments.Contract == "Give.Segments.Fixed.v1", "Contract identity changed");

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static T Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static bool Unexpected(ReadOnlySpan<byte> _, long index) =>
    throw new Exception($"Unexpected visitor call at {index}");

// Use a nonzero base offset. Overlaps checks the backing storage and the exact
// start address independently of the contents (which can repeat).
static void Compare(int width, int length, int stop, int fragment)
{
    var storage = new byte[length + 9];
    new Random(length).NextBytes(storage);
    int expected = Math.Min(length / width, stop);
    bool truncated = expected < stop && length % width != 0;
    foreach (bool stream in new[] { false, true })
    {
        int calls = 0, consumed = 0;
        using var probe = new Forward(destination =>
        {
            Require(calls < stop, "Read after stop");
            Require(destination.Length > 0 && destination.Length <= width - consumed % width,
                "Read outside requested segment");
            int take = Math.Min(Math.Min(destination.Length, fragment), length - consumed);
            storage.AsSpan(5 + consumed, take).CopyTo(destination);
            consumed += take;
            return take;
        });

        bool Check(ReadOnlySpan<byte> bytes, long index)
        {
            Require(index == calls && calls < expected, "Wrong segment index");
            ReadOnlySpan<byte> source = storage.AsSpan(5 + calls * width, width);
            Require(bytes.SequenceEqual(source), "Wrong segment bytes");
            if (stream) Require(consumed == (calls + 1) * width, "Unexpected read position");
            else Require(source.Overlaps(bytes, out int offset) && offset == 0, "Copied input span");
            return ++calls < stop;
        }
        void Run()
        {
            if (stream) Segments.Visit(probe, width, Check);
            else Segments.Visit(storage.AsSpan(5, length), width, Check);
        }

        if (truncated)
        {
            var failure = Throws<InvalidDataException>(Run);
            Require(failure.Message.Contains($"byte offset {expected * width}."), "Wrong tail offset");
        }
        else Run();
        Require(calls == expected && !probe.Closed, "Wrong callback count or ownership");
        if (stream) Require(consumed == (calls == stop ? calls * width : length), "Read ahead");
    }
}

int pairs = 0;
foreach (int width in new[] { 1, 2, 3, 7, 32 })
foreach (int length in Enumerable.Range(0, 4 * width + 1))
foreach (int stop in new[] { 1, 2, int.MaxValue })
foreach (int fragment in new[] { 1, 3, 64 })
{
    Compare(width, length, stop, fragment);
    pairs++;
}
Compare(maxWidth, maxWidth + 1, 1, 8191);
Compare(maxWidth, maxWidth + 1, int.MaxValue, 8191);
pairs += 2;

using var untouched = new Forward(_ => throw new Exception("Unexpected read"));
foreach (int width in new[] { int.MinValue, -1, 0, maxWidth + 1, int.MaxValue })
{
    Throws<ArgumentOutOfRangeException>(() => Segments.Visit(untouched, width, Unexpected));
    Throws<ArgumentOutOfRangeException>(() => Segments.Visit("x"u8, width, Unexpected));
}
Throws<ArgumentNullException>(() => Segments.Visit((Stream)null!, 1, Unexpected));
Throws<ArgumentNullException>(() => Segments.Visit(untouched, 1, null!));
Throws<ArgumentNullException>(() => Segments.Visit("x"u8, 1, null!));

using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    Throws<OperationCanceledException>(() => Segments.Visit(untouched, 1, Unexpected, cancelled.Token));
    Throws<OperationCanceledException>(() => Segments.Visit(""u8, 1, Unexpected, cancelled.Token));
}

foreach (int count in new[] { 0, 1, 2 })
{
    using var source = new CancellationTokenSource();
    using var input = new Forward(bytes =>
    {
        bytes.Clear();
        source.Cancel();
        return count;
    });
    var error = Throws<OperationCanceledException>(() => Segments.Visit(input, 2, Unexpected, source.Token));
    Require(error.CancellationToken == source.Token && input.Reads == 1 && !input.Closed,
        "Cancellation lost on read");
}

foreach (bool stream in new[] { false, true })
foreach (bool more in new[] { false, true })
{
    using var source = new CancellationTokenSource();
    using var input = new MemoryStream([0, 1, 2]);
    bool Cancel(ReadOnlySpan<byte> _, long index)
    {
        source.Cancel();
        return more;
    }
    var error = Throws<OperationCanceledException>(() =>
    {
        if (stream) Segments.Visit(input, 2, Cancel, source.Token);
        else Segments.Visit("abc"u8, 2, Cancel, source.Token);
    });
    Require(error.CancellationToken == source.Token && input.Position == (stream ? 2 : 0),
        "Cancellation lost on visitor return");
}

// A stopped traversal leaves the actual stream usable at the next segment.
using (var input = new MemoryStream([99, 1, 2, 3, 4, 5]))
{
    input.Position = 1;
    Segments.Visit(input, 2, (bytes, i) => false);
    Require(input.ReadByte() == 3, "Lost next byte after early stop");
    var failure = new InvalidOperationException("Visitor failed");
    var error = Throws<InvalidOperationException>(() =>
        Segments.Visit(input, 1, (bytes, i) => throw failure));
    Require(error == failure && input.ReadByte() == 5, "Visitor failure changed stream state");
}
foreach (int badCount in new[] { -1, 3 })
{
    using var input = new Forward(_ => badCount);
    Throws<InvalidDataException>(() => Segments.Visit(input, 2, Unexpected));
}
using (var input = new Forward(_ => throw new IOException("Read failed")))
{
    Throws<IOException>(() => Segments.Visit(input, 2, Unexpected));
    Require(input.Reads == 1 && !input.Closed, "Retried or disposed on read failure");
}

// Generate more than 4 GiB in bounded memory, then demand a short tail.
const long fullBytes = (1L << 32) + maxWidth;
long remaining = fullBytes + 1, visited = 0;
using (var input = new Forward(bytes =>
{
    int count = (int)Math.Min(remaining, bytes.Length);
    bytes[..count].Fill(42);
    remaining -= count;
    return count;
}))
{
    var error = Throws<InvalidDataException>(() => Segments.Visit(input, maxWidth, (bytes, index) =>
    {
        Require(index == visited++ && bytes.Length == maxWidth && bytes[^1] == 42, "Large stream mismatch");
        return true;
    }));
    Require(error.Message.Contains("byte offset 4296015872.") && visited == 4097 && remaining == 0,
        "Large stream offset truncated");
}

Console.WriteLine($"PASS {pairs} span/stream pairs, borrowed storage, exact demand, validation, " +
    "cancellation, failure propagation, ownership and >4 GiB tail offset.");

PacketChecks.Run();

sealed class Forward(Func<Span<byte>, int> read) : Stream
{
    public bool Closed { get; private set; }
    public int Reads { get; private set; }
    public override bool CanRead => !Closed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        Reads++;
        return read(buffer);
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
