// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

int readerChecks = ReaderChecks.Run(), loopChecks = LoopChecks.Run(), sourceChecks = SourceChecks.Run();
Console.Error.WriteLine($"PASS {readerChecks} reader, {loopChecks} loop and {sourceChecks} frozen source checks");
const int MiB = 1 << 20;
int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
void Reject<T>(Action action, string reason = "") where T : Exception
{
    try { action(); }
    catch (T e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { checks++; return; }
    throw new Exception($"Missing {typeof(T).Name} {reason}");
}
static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
static Stream Never(FrozenBlob _) => throw new Exception("Unexpected payload access.");
var limits = new FrozenTableLimits();
string raw = FrozenReference.RawBytesTypeId;
string other = Hash("other type"u8);
byte[] a = [1, 2, 3, 4], b = [11, 12];
var x = new FrozenBlob(a.Length, Hash(a));
var y = new FrozenBlob(b.Length, Hash(b));
FrozenBinding[] uses = [new(x, raw, 1, 2), new(y, raw, 0, 2), new(x, other, 1, 2), new(x, raw, 4, 0), new(x, raw, 1, 2)];
Stream Open(FrozenBlob blob) => new ShortReads(blob == x ? a : b);
using var file = new MemoryStream();
var built = FrozenTable.Create(file, uses, Open, limits);
var expected = Enumerable.Range(0, uses.Length).Select(built.ReferenceAt).ToArray();
byte[] wire = file.ToArray();
Array.Clear(file.GetBuffer());
var input = new ShortReads(wire);
var table = FrozenTable.Load(input, built.Pin, limits);
Array.Clear(input.Exposed!);
table.Index.ValidateBindings(expected);
var view = table.Resolve(0, expected[0]);
var exported = view.ToArray();
exported[0] = 0;
view.CopyTo(exported);
Check(exported.SequenceEqual(new byte[] { 2, 3 }) && view[0] == 2 && view.ByteAt(1) == 3, "window");
Check(view.Slice(2, 0).Count == 0 && table.Resolve(3, expected[3]).Count == 0, "empty window");
Check(expected[0] != expected[2] && expected[0] == expected[4], "typed alias");
Check(built.StoredBytes == 6 && built.ReferencedBytes == 8 && built.BindingCount == 5, "costs");
Reject<ArgumentOutOfRangeException>(() => view.Slice(int.MaxValue, 1));
Reject<ArgumentOutOfRangeException>(() => view.Slice(1, int.MaxValue));
Reject<ArgumentOutOfRangeException>(() => view.Slice(0, -1));
Reject<ArgumentOutOfRangeException>(() => _ = view[-1]);
Reject<InvalidDataException>(() => view.ByteAt(2), "Byte index out of range.");
Reject<ArgumentOutOfRangeException>(() => table.Resolve(-1, expected[0]));
Reject<InvalidDataException>(() => table.Resolve(0, expected[1]));
Reject<InvalidDataException>(() => table.Resolve(0, expected[0] with { TypeId = other }));
Reject<InvalidDataException>(() => built.ValidateBindings(expected.AsSpan(1)));
Reject<InvalidDataException>(() => built.ValidateBindings([.. expected.Reverse()]));
Reject<InvalidDataException>(() => EntryPackage.Read(wire));
Reject<InvalidDataException>(() => ScalarPlan.Read(wire));
Reject<InvalidDataException>(() => ScalarComposition.Read(wire));
Reject<InvalidDataException>(() => FrozenTable.Verify(new ShortReads(wire), null!));
Reject<InvalidDataException>(() => FrozenTable.Verify(new ShortReads(wire), other));
Reject<InvalidDataException>(() => FrozenTable.Verify(new ShortReads([.. wire, 0]), built.Pin));
Reject<InvalidDataException>(() => FrozenTable.Load(new ShortReads(wire[..^1]), built.Pin, limits));
Reject<InvalidDataException>(() => FrozenTable.Verify(new ShortReads(wire[..18]), built.Pin));
Reject<InvalidDataException>(() => FrozenTable.Load(new MemoryStream([.. wire, 0]), built.Pin, limits));
Reject<InvalidDataException>(() => FrozenTable.Verify(new BadRead(), built.Pin));
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, uses, _ => new BadRead(), limits));
Reject<IOException>(() => FrozenTable.Create(Stream.Null, uses, _ => throw new IOException(), limits));
Reject<ArgumentOutOfRangeException>(() => FrozenTable.Create(Stream.Null, uses, Never, limits with { BuildBytes = -1 }));
var tampered = (byte[])wire.Clone();
tampered[^1] ^= 1;
Reject<InvalidDataException>(() => FrozenTable.Load(new ShortReads(tampered), built.Pin, limits), "digest");
int directory = wire.Length - 6;
void Broken(Action<byte[]> edit, string reason)
{
    var copy = (byte[])wire.Clone();
    edit(copy);
    Reject<InvalidDataException>(() => FrozenTable.Verify(new ShortReads(copy), Hash(copy.AsSpan(0, directory))), reason);
}
Broken(d => d[7]++, "version");
Broken(d => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(8), -1), "counts");
Broken(d => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(12), 65537), "counts");
Broken(d => d.AsSpan(16, 40).CopyTo(d.AsSpan(56)), "Duplicate");
Broken(d => BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(48), long.MaxValue), "length");
Broken(d => d[96]++, "identity");
Broken(d => d[128]++, "identity");
Broken(d => d[160]++, "identity");
Broken(d => d[^1]++, "digest");
static void Change(byte[] data, int field, long value)
{
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(96 + field), value);
    SHA256.HashData([.. "FrozenResources/reference/1\0"u8, .. data.AsSpan(128, 80)]).CopyTo(data, 96);
}
Broken(d => Change(d, 96, long.MaxValue), "outside");
Broken(d => Change(d, 104, -1), "outside");
Broken(d => d.AsSpan(96, 112).CopyTo(d.AsSpan(208)), "Unreferenced");
using var reordered = new MemoryStream();
var swapped = FrozenTable.Create(reordered, [uses[1], uses[0], .. uses.AsSpan(2)], Open, limits);
Check(swapped.Pin != built.Pin && swapped.ReferenceAt(1) == expected[0], "stable ID and ordered pin");
Reject<InvalidDataException>(() => FrozenTable.Verify(new MemoryStream(reordered.ToArray()), built.Pin));
Reject<InvalidDataException>(() => swapped.ValidateBindings(expected));
Reject<ArgumentException>(() => FrozenTable.Create(reordered, uses, Never, limits));
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, [new(x, raw, -1, 0)], Never, limits));
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, [new(x, "invalid", 0, 1)], Never, limits));
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, [new(x, raw, 0, 1), new(x with { Length = 3 }, raw, 0, 1)], Never, limits));
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, uses, _ => null!, limits), "Missing");
foreach (var bad in new byte[][] { [1, 2, 3], [1, 2, 3, 4, 5], [1, 2, 3, 5] })
    Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null, [uses[0]], _ => new ShortReads(bad), limits));
foreach (var small in new[]
{
    limits with { Blobs = 1 }, limits with { Bindings = 4 }, limits with { BlobBytes = 3 },
    limits with { StoredBytes = 5 }, limits with { ReferencedBytes = 7 }
})
{
    Reject<FrozenTableLimitException>(() => FrozenTable.Create(Stream.Null, uses, Never, small));
    var refused = new ShortReads(wire);
    Reject<FrozenTableLimitException>(() => FrozenTable.Load(refused, built.Pin, small));
    Check(refused.Position <= directory, "read before policy");
}
Reject<FrozenTableLimitException>(() => FrozenTable.Create(Stream.Null, uses, Never, limits with { BuildBytes = 5 }));
var empty = new MemoryStream();
var none = FrozenTable.Create(empty, [], Never, new(0, 0, 0, 0, 0, 0));
empty.Position = 0;
Check(FrozenTable.Verify(empty, none.Pin).BindingCount == 0, "empty frame");
using var zero = new MemoryStream();
var z = FrozenTable.Create(zero, [new(new(0, Hash([])), raw, 0, 0)], _ => new MemoryStream(), limits);
zero.Position = 0;
Check(FrozenTable.Load(zero, z.Pin, limits).Resolve(0, z.ReferenceAt(0)).Count == 0, "empty blob");
var max = new FrozenBlob(FrozenIndex.MaxBlobBytes, Hash([]));
var repeated = new FrozenBinding(max, raw, 0, max.Length);
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null,
    Enumerable.Repeat(repeated, 1025).ToArray(), Never, new(ReferencedBytes: long.MaxValue, BlobBytes: int.MaxValue)),
    "reference limit");
Reject<InvalidDataException>(() => FrozenTable.Create(Stream.Null,
    Enumerable.Range(0, 5).Select(i => repeated with { Blob = max with { Sha256 = Hash([(byte)i]) } }).ToArray(),
    Never, new(BlobBytes: int.MaxValue)), "storage limit");

using var stop = new CancellationTokenSource();
Reject<OperationCanceledException>(() => FrozenTable.Load(new ShortReads(wire, stop, directory + 1), built.Pin, limits, stop.Token));
using var buildStop = new CancellationTokenSource();
Reject<OperationCanceledException>(() => FrozenTable.Create(Stream.Null, [uses[0]], _ => new ShortReads(a, buildStop, 1),
    limits, buildStop.Token));
Check(FrozenTable.Verify(new ShortReads(wire), built.Pin).Pin == built.Pin, "retry");
Console.WriteLine(JsonSerializer.Serialize(new { built.Pin, frame = Convert.ToHexStringLower(wire) }));

// The test assembly alone references the compiler. A checked Give producer
// supplies ordinary bounded values without any new scalar operation.
string code = "bytes main(int n){var x=ConcatBytes(Byte(n),Byte(n+1));" +
    string.Concat(Enumerable.Repeat("x=ConcatBytes(x,x);", 15)) + "return x;}";
var plan = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(code, "Chunk.gv"))).Scalar!;
var chunk = (byte[])ScalarRunner.RunChecked(plan, 42);
Check(chunk.Length == FrozenTable.ChunkBytes, "producer chunk");
foreach (int size in new[] { 4 * MiB, 16 * MiB })
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (int i = 0; i < size; i += chunk.Length) hash.AppendData(chunk);
    var blob = new FrozenBlob(size, Convert.ToHexStringLower(hash.GetHashAndReset()));
    FrozenBinding whole = new(blob, raw, 0, size);
    var exact = new FrozenTableLimits(1, 3, size, size, 2L * size + 1, size);
    using var frame = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
        FileShare.None, 65536, FileOptions.DeleteOnClose);
    int opens = 0;
    long start = GC.GetAllocatedBytesForCurrentThread();
    var index = FrozenTable.Create(frame, [whole, whole, new(blob, raw, size - 1, 1)],
        _ => { opens++; return new ShortReads(chunk, length: size); }, exact);
    long create = GC.GetAllocatedBytesForCurrentThread() - start;
    Check(opens == 1 && index.BlobCount == 1 && index.StoredBytes == size && frame.Length == size + 392, "single blob");
    frame.Position = 0;
    start = GC.GetAllocatedBytesForCurrentThread();
    var verified = FrozenTable.Verify(frame, index.Pin);
    long verify = GC.GetAllocatedBytesForCurrentThread() - start;
    frame.Position = 0;
    start = GC.GetAllocatedBytesForCurrentThread();
    var resident = FrozenTable.Load(frame, index.Pin, exact with { BuildBytes = 0 });
    long load = GC.GetAllocatedBytesForCurrentThread() - start;
    Check(create < MiB && verify < MiB && load < size + MiB, "whole payload copy");
    frame.SetLength(0);
    var key = verified.ReferenceAt(0);
    var full = resident.Resolve(1, key);
    Check(full.Count == size && full[^1] == 43 && resident.Resolve(2, index.ReferenceAt(2))[0] == 43, "resident");
    Reject<InvalidDataException>(() => full.ToArray());
    Check(full.Slice(0, MiB).ToArray().Length == MiB, "owned ceiling");
    start = GC.GetAllocatedBytesForCurrentThread();
    long sum = 0;
    for (int i = 0; i < 65536; i++) sum += resident.Resolve(i % 2, key).ByteAt(i);
    long reads = GC.GetAllocatedBytesForCurrentThread() - start;
    Check(sum == 65536L * 85 / 2 && reads < 4096, "reference copies");
    Parallel.For(0, 4096, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
    {
        if (resident.Resolve(i % 2, key)[size - 1 - i] != 43 - i % 2) throw new Exception("shared view");
    });
    Console.WriteLine(JsonSerializer.Serialize(new { size, index.Pin, key.Id, create, verify, load, reads, sum }));
}
Console.WriteLine($"PASS {checks} frozen table checks");

sealed class ShortReads(byte[] source, CancellationTokenSource? cancel = null, long at = 0, int? length = null)
    : MemoryStream()
{
    private int cursor;
    public byte[]? Exposed { get; private set; }
    public override bool CanSeek => false;
    public override long Position { get => cursor; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count > 65536) throw new Exception("unbounded transfer");
        Exposed = buffer;
        int pos = cursor % source.Length;
        int n = Math.Min(Math.Min(count, 8191), Math.Min(source.Length - pos, (length ?? source.Length) - cursor));
        source.AsSpan(pos, n).CopyTo(buffer.AsSpan(offset));
        cursor += n;
        if (cursor >= at) cancel?.Cancel();
        return n;
    }
}

sealed class BadRead : MemoryStream
{
    public override bool CanSeek => false;
    public override int Read(byte[] buffer, int offset, int count) => count + 1;
}
