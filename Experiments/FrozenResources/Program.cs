// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FrozenResources;

const int MiB = 1 << 20;
const int TableBytes = 4 * MiB;
const int RecordBytes = 16 * MiB;
const int Total = TableBytes + RecordBytes;
const int Rows = RecordBytes / 16;

static void Check(bool success, string label)
{
    if (!success) throw new InvalidOperationException(label);
}

static void Reject<T>(Action call, string expected = "") where T : Exception
{
    try { call(); }
    catch (T e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name} {expected}");
}

static int Value(int i) => unchecked(i * 104729 - 0x60354241);

static FrozenStore Build(out Limits limits)
{
    byte[] table = new byte[TableBytes], records = new byte[RecordBytes];
    for (int i = 0; i < Rows; i++)
    {
        int value = Value(i);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(4 * i), value);
        var row = records.AsSpan(16 * i, 16);
        BinaryPrimitives.WriteInt32LittleEndian(row, i);
        BinaryPrimitives.WriteInt32LittleEndian(row[4..], value);
        BinaryPrimitives.WriteInt32LittleEndian(row[8..], ~value);
        BinaryPrimitives.WriteInt32LittleEndian(row[12..], i ^ value);
    }
    var inputs = new ReadOnlyMemory<byte>[] { table, records, table.ToArray() };
    Window[] windows = [
        new(0, 0, TableBytes), new(1, 0, RecordBytes), new(2, 0, TableBytes),
        new(1, RecordBytes - 16, 16), new(1, RecordBytes, 0),
        .. Enumerable.Repeat(new Window(1, 0, RecordBytes), 8)];
    var exact = limits = new(Total, windows.Sum(w => w.Length), inputs.Length, windows.Length,
        RecordBytes, Total + TableBytes);
    Reject<InvalidDataException>(() => FrozenStore.Freeze(inputs, windows,
        exact with { BuilderInputBytes = exact.BuilderInputBytes - 1 }), "BuilderInputBytes");
    var store = FrozenStore.Freeze(inputs, windows, exact);
    Check(store.StoredBytes == Total && store.ReferencedBytes == exact.ReferencedBytes, "accounting");
    var index = store.ExportIndex();
    Check(index.Blobs.Length == 2 && index.Windows[2].Resource == 0, "deduplication");
    for (int i = 0; i < 2; i++)
        Check(index.Blobs[i].Sha256 == Convert.ToHexStringLower(SHA256.HashData(inputs[i].Span)), "digest");
    Array.Fill(table, (byte)0);
    Array.Fill(records, (byte)0);
    Check(store.Resolve(0).Int32LE(0) == Value(0) &&
        store.Resolve(3).Int32LE(4) == Value(Rows - 1), "builder leaked");
    return store;
}

static long Requests(FrozenStore store, int seed, int count)
{
    long sum = 0;
    for (int step = 0; step < count; step++)
    {
        int i = unchecked(seed + step * 65537) & (Rows - 1);
        var table = store.Resolve((step & 1) * 2);
        var records = store.Resolve(5 + (step & 7));
        var row = records.Element(i, 16);
        int lookup = table.Element(i, 4).Int32LE(0);
        Check(lookup == Value(i) && row.Int32LE(0) == i &&
            row.Int32LE(4) == lookup && row.Slice(8, 8).Int32LE(0) == ~lookup &&
            row.Int32LE(12) == (i ^ lookup), "request mismatch");
        sum += lookup;
    }
    return sum;
}

static void Bounds(FrozenStore store)
{
    var a = store.Resolve(0);
    var b = store.Resolve(1);
    Check(a.SharesStorage(store.Resolve(2)) && !a.SharesStorage(b), "table sharing");
    for (int i = 3; i < 13; i++) Check(b.SharesStorage(store.Resolve(i)), "record sharing");
    Check(store.Resolve(4).Length == 0 && b.Slice(b.Length, 0).Length == 0, "empty tail");
    Check(b.Element(Rows - 1, 16).Int32LE(4) == Value(Rows - 1), "final record");
    Reject<ArgumentOutOfRangeException>(() => store.Resolve(4).Byte(0));
    Reject<ArgumentOutOfRangeException>(() => store.Resolve(3).Int32LE(13));
    Reject<ArgumentOutOfRangeException>(() => store.Resolve(-1));
    Reject<ArgumentOutOfRangeException>(() => store.Resolve(13));
    Reject<ArgumentOutOfRangeException>(() => b.Element(0, 0));
    Reject<ArgumentOutOfRangeException>(() => b.Element(0, 3));
    Reject<ArgumentOutOfRangeException>(() => b.Slice(1, -1));
    Reject<ArgumentOutOfRangeException>(() => b.Slice(1, long.MaxValue));
    Reject<ArgumentOutOfRangeException>(() => b.Slice(1, 8).Slice(7, 2));
    foreach (long offset in new[] { long.MinValue, -1L, RecordBytes, long.MaxValue })
    {
        Reject<ArgumentOutOfRangeException>(() => b.Int32LE(offset));
        Reject<ArgumentOutOfRangeException>(() => b.Slice(offset, 1));
        Reject<ArgumentOutOfRangeException>(() => b.Element(offset, 16));
    }
    Reject<ArgumentOutOfRangeException>(() => b.Element(Rows, 16));
    Span<byte> target = stackalloc byte[4];
    a.CopyTo(0, target);
    Check(BinaryPrimitives.ReadInt32LittleEndian(target) == Value(0), "copy");
    target.Clear();
    Check(a.Int32LE(0) == Value(0), "escaped writable alias");
    // An exported descriptor can be passed to arbitrary model tooling.
    var exported = store.ExportIndex();
    ImmutableCollectionsMarshal.AsArray(exported.Windows)![0] = new(99, -1, -1);
    Check(store.Resolve(0).Length == TableBytes, "mutable metadata alias");
}

static void Admission(FrozenStore store, Limits exact, FileStream file)
{
    var index = store.ExportIndex();
    var limits = exact with { Resources = 2 };
    void Invalid(Manifest proposed, Limits budget, string error)
    {
        file.Position = 0;
        Reject<InvalidDataException>(() => FrozenStore.Load(proposed, store.Pin, file, budget), error);
        Check(file.Position == 0, "payload touched before metadata approval");
    }
    Invalid(index, limits with { ResourceBytes = RecordBytes - 1 }, "ResourceBytes");
    Invalid(index, limits with { StoredBytes = Total - 1 }, "StoredBytes");
    Invalid(index, limits with { ReferencedBytes = limits.ReferencedBytes - 1 }, "ReferencedBytes");
    Invalid(index, limits with { References = index.Windows.Length - 1 }, "References");
    Invalid(index, limits with { Resources = 1 }, "Resources");
    foreach (var w in new Window[] { new(2, 0, 0), new(-1, 0, 0), new(0, -1, 0),
        new(0, 1, -1), new(0, long.MaxValue, 1), new(0, 2, long.MaxValue), new(0, TableBytes, 1) })
        Invalid(index with { Windows = index.Windows.SetItem(12, w) }, limits, "resource");
    Invalid(index with { Windows = index.Windows.SetItem(3, new(1, 0, 16)) }, limits, "Unapproved");
    Invalid(index with { Windows = index.Windows.SetItem(2, new(1, 0, TableBytes)) }, limits, "Unapproved");
    var record = index.Blobs[1];
    foreach (var bad in new Blob[] { new(-1, record.Sha256), new(long.MaxValue, record.Sha256),
        new(RecordBytes, "abc"), new(RecordBytes, null!), index.Blobs[0] })
        Invalid(index with { Blobs = index.Blobs.SetItem(1, bad) }, limits, "");
    Invalid(index with { Blobs = index.Blobs.SetItem(1, new(RecordBytes, new string('0', 64))) },
        limits, "Unapproved");
    Reject<OperationCanceledException>(() => FrozenStore.Load(index, store.Pin, file, limits, new(true)));
    Reject<InvalidDataException>(() => FrozenStore.Load(index, "stale", file, limits), "Unapproved");
    file.SetLength(Total + 1);
    Invalid(index, limits, "length");
    file.SetLength(Total);
    // Flip bytes in the first table and at the very end of the last record.
    foreach (int offset in new[] { 0, Total - 1 })
    {
        file.Position = offset;
        byte original = (byte)file.ReadByte();
        file.Position = offset;
        file.WriteByte((byte)(original ^ 1));
        file.Position = 0;
        Reject<InvalidDataException>(() => FrozenStore.Load(index, store.Pin, file, limits), "digest mismatch");
        file.Position = offset;
        file.WriteByte(original);
    }
}

static void SmallControls()
{
    var limits = new Limits(4, 4, 2, 2, 4, 8);
    static FrozenStore Small(byte n, Limits l) => FrozenStore.Freeze(
        [new byte[] { 1, 2, 3, n }, ReadOnlyMemory<byte>.Empty], [new(0, 0, 4), new(1, 0, 0)], l);
    var store = Small(4, limits);
    var index = store.ExportIndex();
    Check(store.Pin == Small(4, limits).Pin && store.Pin != Small(5, limits).Pin, "pin stability");
    Reject<InvalidDataException>(() => Small(4, limits with { StoredBytes = 3 }), "StoredBytes");
    Reject<InvalidDataException>(() => Small(4, limits with { ReferencedBytes = 3 }), "ReferencedBytes");
    Reject<InvalidDataException>(() => FrozenStore.Freeze([new byte[] { 1 }], [], limits), "Unreferenced");
    Reject<ArgumentOutOfRangeException>(() => Small(4, limits with { References = -1 }));
    Reject<InvalidDataException>(() => FrozenStore.Load(index, store.Pin, new Fragments([1, 2, 3]), limits), "Truncated");
    Reject<InvalidDataException>(() => FrozenStore.Load(index, store.Pin, new Fragments([1, 2, 3, 4, 5]), limits), "Trailing");
    using var stop = new CancellationTokenSource();
    Reject<OperationCanceledException>(() => FrozenStore.Load(index, store.Pin,
        new Fragments([1, 2, 3, 4], stop), limits, stop.Token));
    var input = new Fragments([1, 2, 3, 4]);
    var loaded = FrozenStore.Load(index, store.Pin, input, limits);
    input.Last![0] = 99;
    ImmutableCollectionsMarshal.AsArray(index.Windows)![0] = new(-1, -1, -1);
    using var output = new CapturingStream();
    loaded.WritePayload(output);
    output.Last![0] = 88;
    Check(loaded.Resolve(0).Byte(0) == 1 && loaded.Resolve(1).Length == 0, "escaped I/O buffer");
}

if (args is ["--manifest"])
{
    ManifestChecks.Run(Build(out _));
    return;
}

SmallControls();
var builder = Build(out var exact);
Bounds(builder);
FrozenStore live;
long loadAllocation;
using (var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
    FileShare.None, 65536, FileOptions.DeleteOnClose))
{
    builder.WritePayload(file);
    Check(file.Length == Total, "unexpected duplicate payload");
    Admission(builder, exact, file);
    file.Position = 0;
    var index = builder.ExportIndex();
    long before = GC.GetAllocatedBytesForCurrentThread();
    live = FrozenStore.Load(index, builder.Pin, file, exact with { Resources = 2 });
    loadAllocation = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(loadAllocation < Total + MiB, "extra snapshot copy");
    file.SetLength(0);
}
Bounds(live);
Requests(live, 23, 2048);
long baseline = GC.GetAllocatedBytesForCurrentThread();
long checksum = Requests(live, 23, Rows);
long allocated = GC.GetAllocatedBytesForCurrentThread() - baseline;
Check(allocated < 4096, "unexpected per-access allocation");
const int workers = 4, requests = 16384;
long[] sums = new long[workers];
Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers },
    worker => sums[worker] = Requests(live, worker, requests));
for (int worker = 0; worker < workers; worker++)
    Check(sums[worker] == Requests(live, worker, requests), "parallel value mismatch");
Console.WriteLine(JsonSerializer.Serialize(new
{
    passed = true, live.Pin, live.StoredBytes, live.ReferencedBytes,
    snapshots = live.ExportIndex().Blobs, references = live.ExportIndex().Windows.Length,
    loadAllocation, sequentialRequests = Rows, allocated, checksum,
    parallelRequests = workers * requests, sums
}));

// Non-seekable short reads, a stream that retains its last destination and
// cancellation during admission exercise the ownership boundary.
sealed class Fragments(byte[] data, CancellationTokenSource? cancel = null) : Stream
{
    private int position;
    public byte[]? Last { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => position; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        Last = buffer;
        if (position == data.Length || count == 0) return 0;
        buffer[offset] = data[position++];
        cancel?.Cancel();
        return 1;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
}

sealed class CapturingStream : MemoryStream
{
    public byte[]? Last { get; private set; }
    public override void Write(byte[] buffer, int offset, int count)
    {
        Last = buffer;
        base.Write(buffer, offset, count);
    }
}
