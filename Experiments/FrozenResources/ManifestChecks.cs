// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FrozenResources;

internal static class ManifestChecks
{
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Id(string value) => Hash(Encoding.UTF8.GetBytes(value));

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static void Reject<T>(Action test, string reason = "") where T : Exception
    {
        try { test(); }
        catch (T ex) when (ex.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} {reason}");
    }

    // Synthetic producer-side type fixtures. The storage codec treats them as opaque.
    private static string RecordType(string scope, string port) =>
        Id("give.frozen.type.v1\0owned-record-json.v1\0" + scope + "\0" + port);

    private static (FrozenManifest Model, FrozenRef[] Uses, byte[] Data) Fixture(bool reversed, bool extra = false)
    {
        ReadOnlyMemory<byte> record = """{"type":"Row","fields":{"z":"42","a":"-3"}}"""u8.ToArray();
        ReadOnlyMemory<byte> other = new byte[] { 3, 2, 1, 0 };
        var module = RecordType("module", "record.Row.z.int.a.int@" + new string('a', 64));
        var local = RecordType("package." + new string('B', 64), "record.Row.z.int.a.int@unit.Test");
        var octets = Id("example.octets");
        ReadOnlyMemory<byte>[] inputs = [record, other, ReadOnlyMemory<byte>.Empty, record];
        Window[] refs = [new(0, 0, record.Length), new(3, 0, record.Length), new(0, 0, record.Length),
            new(1, 1, 2), new(1, 4, 0), new(2, 0, 0)];
        string[] types = [module, local, module, octets, octets, octets];
        if (extra)
        {
            inputs = [.. inputs, new byte[] { 8, 9 }];
            refs = [.. refs, new Window(4, 0, 2)];
            types = [.. types, octets];
        }
        if (reversed)
        {
            Array.Reverse(inputs);
            Array.Reverse(refs);
            Array.Reverse(types);
            for (int i = 0; i < refs.Length; i++)
                refs[i] = refs[i] with { Resource = inputs.Length - 1 - refs[i].Resource };
        }
        var store = FrozenStore.Freeze(inputs, refs, new());
        using var payload = new MemoryStream();
        var (model, uses) = FrozenManifest.Build(store, types, payload);
        return (model, uses, payload.ToArray());
    }

    private static void Corrupt(byte[] original, string pin)
    {
        const int blob = 16, row = blob + 3 * 40;
        static void Rehash(byte[] bytes, int at)
        {
            byte[] data = [.. "FrozenResources/reference/1\0"u8, .. bytes.AsSpan(at + 32, 80)];
            SHA256.HashData(data).CopyTo(bytes, at);
        }
        void Invalid(Action<byte[]> edit, string reason, bool repin = true)
        {
            var b = (byte[])original.Clone();
            edit(b);
            Reject<InvalidDataException>(() => FrozenManifest.Read(new MemoryStream(b),
                repin ? Hash(b) : pin), reason);
        }
        static void Swap(byte[] b, int start, int size)
        {
            byte[] save = b.AsSpan(start, size).ToArray();
            b.AsSpan(start + size, size).CopyTo(b.AsSpan(start));
            save.CopyTo(b, start + size);
        }
        Invalid(b => b[0] ^= 1, "Unknown");
        Invalid(b => Array.Reverse(b, 8, 4), "count");
        Invalid(b => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), -1), "count");
        Invalid(b => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), 65537), "count");
        Invalid(b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(blob + 32), -1), "length");
        Invalid(b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(blob + 32), (256L << 20) + 1), "length");
        Invalid(b => Swap(b, blob, 40), "unordered frozen blob");
        Invalid(b => Array.Copy(b, blob, b, blob + 40, 40), "Duplicate");
        Invalid(b => Swap(b, row, 112), "unordered frozen reference");
        Invalid(b => Array.Copy(b, row, b, row + 112, 112), "Duplicate");
        foreach (int field in new[] { 0, 32, 64, 96, 104 })
        {
            Invalid(b => b[row + field] ^= 1, "pin mismatch", false);
            Invalid(b => b[row + field] ^= 1, "identity mismatch");
        }
        Invalid(b =>
        {
            // Redirect to a real different payload without changing identity.
            int src = b.AsSpan(blob, 32).SequenceEqual(b.AsSpan(row + 64, 32)) ? blob + 40 : blob;
            Array.Copy(b, src, b, row + 64, 32);
        }, "identity mismatch");
        Invalid(b => { b[row + 32] ^= 1; Rehash(b, row); }, "pin mismatch", false);
        Invalid(b => { b.AsSpan(row + 64, 32).Clear(); Rehash(b, row); }, "Unknown frozen blob");
        foreach (int field in new[] { 96, 104 })
        foreach (long invalid in new[] { -1L, long.MaxValue })
            Invalid(b =>
            {
                BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(row + field), invalid);
                Rehash(b, row);
            }, "outside blob");
        Reject<InvalidDataException>(() => FrozenManifest.Read(new MemoryStream(original), ""), "SHA-256");
        Reject<InvalidDataException>(() => FrozenManifest.Read(new Fragments(original[..^1]), pin), "Truncated");
        Reject<InvalidDataException>(() => FrozenManifest.Read(new Fragments([.. original, 0]), pin), "Trailing");
        Reject<InvalidDataException>(() => FrozenManifest.Read(new MemoryStream(original[..^1]), pin), "length");
        using var stop = new CancellationTokenSource();
        Reject<OperationCanceledException>(() =>
            FrozenManifest.Read(new Fragments(original, stop), pin, stop.Token));
    }

    private static void ModelLimits()
    {
        // All descriptors are small. Never allocate the declared payload sizes.
        static void Probe(int count, int refs, long size, string message)
        {
            var bytes = new byte[16 + 40 * count + 112 * refs];
            "FRZMAN01"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), count);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), refs);
            for (int i = 0; i < count; i++)
            {
                int pos = 16 + 40 * i;
                bytes[pos] = (byte)(i + 1);
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(pos + 32), size);
            }
            var rows = new List<byte[]>();
            for (int i = 0; i < refs; i++)
            {
                var row = new byte[112];
                BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(32), i);
                row[64] = 1;
                BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(104), size);
                byte[] preimage = [.. "FrozenResources/reference/1\0"u8, .. row[32..]];
                SHA256.HashData(preimage).CopyTo(row, 0);
                rows.Add(row);
            }
            rows.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
            for (int i = 0; i < refs; i++) rows[i].CopyTo(bytes, 16 + 40 * count + 112 * i);
            if (message.Length == 0)
            {
                var model = FrozenManifest.Read(new MemoryStream(bytes), Hash(bytes));
                Check(model.ReferencedBytes == 256L << 30, "exact reference limit");
            }
            else Reject<InvalidDataException>(() =>
                FrozenManifest.Read(new MemoryStream(bytes), Hash(bytes)), message);
        }
        Probe(5, 0, 256L << 20, "Aggregate");
        Probe(1, 1024, 256L << 20, "");
        Probe(1, 1025, 256L << 20, "Aggregate");
        Probe(2, 1, 1, "Unreferenced");
    }

    private static long Scan(FrozenManifest.Resident ready, FrozenRef[] uses, int count)
    {
        long sum = 0;
        for (int i = 0; i < count; i++)
        {
            var table = ready.Resolve(uses[(i & 1) * 2]);
            var row = ready.Resolve(uses[1]).Element(i, 16);
            int n = table.Int32LE(4 * i);
            Check(row.Int32LE(0) == i && n == row.Int32LE(4), "stable lookup");
            sum += n;
        }
        return sum;
    }

    public static void Run(FrozenStore large)
    {
        var (model, uses, data) = Fixture(false);
        var alt = Fixture(true);
        var bytes = model.Encode();
        Check(alt.Model.Pin == model.Pin && bytes.SequenceEqual(alt.Model.Encode()) &&
            data.SequenceEqual(alt.Data) && uses.SequenceEqual(alt.Uses.Reverse()), "canonical order");
        Check(uses[0] == uses[2] && uses[0].Id != uses[1].Id && uses[4].Id != uses[5].Id, "typed IDs");
        Check(model is { BlobCount: 3, ReferenceCount: 5, StoredBytes: 47, ReferencedBytes: 88 }, "canonical counts");
        var decoded = FrozenManifest.Read(new Fragments(bytes), model.Pin);
        // Replacing an entire approved model still cannot redirect a previously bound use.
        static (FrozenManifest Model, FrozenRef[] Uses) Single(int offset, string type)
        {
            var one = FrozenStore.Freeze([new byte[] { 5, 9 }], [new(0, offset, 1)], new());
            return FrozenManifest.Build(one, [type], Stream.Null);
        }
        var single = Single(0, Id("A"));
        foreach (var replacement in new[] { Single(1, Id("A")), Single(0, Id("B")) })
        {
            var changed = FrozenManifest.Read(new MemoryStream(replacement.Model.Encode()), replacement.Model.Pin);
            Reject<InvalidDataException>(() => changed.Length(single.Uses[0]), "mistyped");
            Check(changed.Length(replacement.Uses[0]) == 1, "replacement binding");
        }
        Check(bytes.SequenceEqual(decoded.Encode()), "decode changed canonical bytes");
        decoded.Verify(new Fragments(data));
        var resident = decoded.Load(new Fragments(data), new(47, 3, 43));
        var a = resident.Resolve(uses[0]);
        Check(a.SharesStorage(resident.Resolve(uses[1])) && a.Length == 43 &&
            resident.Resolve(uses[3]).Byte(0) == 2 && resident.Resolve(uses[4]).Length == 0 &&
            resident.Resolve(uses[5]).Length == 0, "loaded views");
        Reject<InvalidDataException>(() => resident.Resolve(uses[0] with { TypeId = uses[1].TypeId }), "mistyped");
        Reject<InvalidDataException>(() => decoded.Length(default), "mistyped");
        Reject<InvalidDataException>(() => decoded.Length(new(new string('0', 64), uses[0].TypeId)), "mistyped");
        var more = Fixture(false, true);
        Check(more.Model.Pin != decoded.Pin && more.Uses.Take(uses.Length).SequenceEqual(uses),
            "stable IDs after unrelated addition");
        var extended = more.Model.Load(new MemoryStream(more.Data), new());
        Check(extended.Resolve(uses[3]).Byte(1) == 1, "unrelated addition invalidated handle");
        Reject<InvalidDataException>(() => resident.Resolve(more.Uses[^1]), "mistyped");
        Reject<InvalidDataException>(() => FrozenManifest.Read(new MemoryStream(more.Model.Encode()), decoded.Pin), "pin");
        var refs = decoded.ExportReferences();
        refs[0] = default;
        Check(decoded.ExportReferences()[0] != default, "descriptor alias");
        Corrupt(bytes, model.Pin);
        ModelLimits();
        var altered = (byte[])data.Clone();
        altered[^1] ^= 1;
        Reject<InvalidDataException>(() => decoded.Verify(new Fragments(altered)), "digest mismatch");
        Reject<InvalidDataException>(() => decoded.Load(new Fragments(altered), new()), "digest mismatch");
        Reject<InvalidDataException>(() => decoded.Verify(new Fragments(data[..^1])), "Truncated");
        Reject<InvalidDataException>(() => decoded.Verify(new Fragments([.. data, 0])), "Trailing");
        using var stop = new CancellationTokenSource();
        Reject<OperationCanceledException>(() => decoded.Verify(new Fragments(data, stop), stop.Token));
        decoded.Verify(new MemoryStream(data));

        var empty = FrozenStore.Freeze([], [], new());
        var none = FrozenManifest.Build(empty, [], Stream.Null).Model;
        FrozenManifest.Read(new MemoryStream(none.Encode()), none.Pin).Load(Stream.Null, new(0, 0, 0));
        Reject<InvalidDataException>(() => FrozenManifest.Build(empty, [Id("unused")], Stream.Null), "one type");
        using var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose);
        var types = Enumerable.Repeat(Id("opaque"), large.ExportIndex().Windows.Length).ToArray();
        types[0] = types[2] = Id("table");
        types[1] = Id("rows");
        Reject<InvalidDataException>(() => FrozenManifest.Build(large,
            [.. types[..^1], "bad-type"], file), "SHA-256");
        Check(file.Length == 0, "bad type emitted payload");
        var item = FrozenManifest.Build(large, types, file);
        var admitted = FrozenManifest.Read(new MemoryStream(item.Model.Encode()), item.Model.Pin);
        file.Position = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        admitted.Verify(file);
        long verifyAllocation = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(verifyAllocation < 1 << 20, "payload materialized by streaming verifier");
        const int total = 20 << 20, largest = 16 << 20;
        file.Position = 0;
        foreach (var small in new Residency[] { new(total-1), new(total, 1), new(total, 2, largest-1) })
        {
            Reject<ResidencyException>(() => admitted.Load(file, small));
            Check(file.Position == 0, "payload consumed on residency refusal");
        }
        var ready = admitted.Load(file, new(total, 2, largest));
        file.SetLength(0);
        Scan(ready, item.Uses, 8192);
        before = GC.GetAllocatedBytesForCurrentThread();
        long sum = Scan(ready, item.Uses, 1 << 20);
        long lookupAllocation = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(sum == -9165138821120L, $"lookup sum {sum}");
        Check(lookupAllocation < 4096, $"lookup allocation {lookupAllocation}");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            passed = true, fixture = new { model.Pin, wire = Convert.ToHexStringLower(bytes),
                payload = Convert.ToHexStringLower(data), uses },
            large = new { admitted.Pin, admitted.StoredBytes, admitted.ReferencedBytes,
                admitted.ReferenceCount, verifyAllocation, lookupAllocation, sum }
        }));
    }
}
