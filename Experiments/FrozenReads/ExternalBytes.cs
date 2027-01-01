// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FrozenResources;
using Monad.Computation;
using Monad.MapExecution;
using Bcl = Monad.Runtime.Library;

namespace FrozenReads;

/// <summary>Host policy, applied before reading the payload. A refusal is retryable.</summary>
public sealed record ReadBudget(Residency Storage, int MaxBindings = 256, long MaxReferencedBytes = 256L << 20);

/// <summary>Detached, pinned binding of a verified scalar reader to external octets.
/// The binding order follows bytes parameters in declared field order.</summary>
public sealed class ExternalBytes
{
    public static string TypeId { get; } = Hash("give.frozen.type.v1\0raw-bytes.v1\0bytes"u8);
    public const int MaxBindings = Plan.MaxActivities;
    public const long MaxReferencedBytes = 1L << 30;
    public const int MaxReaderBytes = 1 << 20;
    private const int Header = 12, Binding = 64;
    public const int MaxDocumentBytes = Header + MaxReaderBytes + FrozenManifest.MaxEncodedBytes + Binding * MaxBindings;

    private readonly ScalarPlan plan;
    private readonly FrozenManifest tables;
    private readonly FrozenRef[] uses;
    internal ReadOnlySpan<FrozenRef> Uses => uses;
    internal FrozenManifest Tables => tables;
    public long ReferencedBytes { get; }
    public long StoredBytes => tables.StoredBytes;
    public int BindingCount => uses.Length;
    public int IntegerCount { get; }
    public string Pin { get; }

    private ExternalBytes(ScalarPlan plan, FrozenManifest tables, FrozenRef[] uses, string pin)
    {
        this.plan = plan;
        this.tables = tables;
        this.uses = uses;
        Pin = pin;
        int count = CheckPlan(plan);
        Require(uses.Length == count, $"Reader needs {count} byte bindings, got {uses.Length}.");
        IntegerCount = (plan.InputLayout?.Leaves.Length ?? 1) - count;
        var remaining = tables.ExportReferences().ToHashSet();
        for (int i = 0; i < uses.Length; i++)
        {
            var use = uses[i];
            Require(use.TypeId == TypeId, $"Binding {i} requires the raw bytes identity.");
            long length;
            try { length = tables.Length(use); }
            catch (InvalidDataException e) { throw new InvalidDataException($"Binding {i} is missing or mistyped.", e); }
            Require(length <= MaxReferencedBytes - ReferencedBytes,
                $"Binding {i} exceeds the {MaxReferencedBytes}-byte structural reference limit.");
            ReferencedBytes += length;
            remaining.Remove(use);
        }
        Require(remaining.Count == 0, "Unbound references in the external byte table.");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    // Enforce non-escape even in a dormant branch. This candidate never treats
    // a large input as an owned array, including inside BCL calls or results.
    private static int CheckPlan(ScalarPlan plan)
    {
        Require(plan.Functions.Count == 0 && plan.Output is "int" or "bool" or "result.int",
            "Expected a scalar read without steps and an int, bool or IntResult output.");
        Require(plan.Input == "bytes" || (plan.InputLayout is { Nested: false } layout &&
            layout.Leaves.All(t => t is "bytes" or "int") && layout.Leaves.Contains("bytes")),
            "Expected bytes or a flat input record containing bytes and optional integers.");
        var steps = plan.Body.Steps;
        foreach (var step in steps)
        {
            var a = step.Activity;
            if (a.Form == Form.Argument) continue;
            bool valid = a.Type switch
            {
                "bytes" or "view" when a.Name is "Copy" or "Select" => true,
                "bytes" => a.Name.StartsWith("Field.", StringComparison.Ordinal) && a.Inputs is [1],
                "view" => a.Name == "Slice",
                "int" or "long" or "bool" or "result.int" => true,
                _ => false
            };
            for (int j = 0; j < a.Inputs.Length; j++)
                if (steps[a.Inputs[j] - 1].Activity.Type is "bytes" or "view")
                    valid &= (j == 0 && a.Name is "ByteAt" or "ByteCount" or "Slice" or "Copy") ||
                        (j > 0 && a.Form == Form.Select);
            Require(valid, $"Unsupported external byte consumer or value '{a.Name}' at slot {a.Id}.");
        }
        return plan.InputLayout?.Leaves.Count(t => t == "bytes") ?? 1;
    }

    public static string Hash(ReadOnlySpan<byte> document) => Convert.ToHexStringLower(SHA256.HashData(document));

    // Versionless lab framing. No production profile is allocated or modified.
    public static byte[] Bind(ScalarPlan reader, FrozenManifest tables, ReadOnlySpan<FrozenRef> bindings)
    {
        Require(bindings.Length is > 0 and <= MaxBindings, $"Expected 1..{MaxBindings} byte bindings.");
        var uses = bindings.ToArray();
        _ = new ExternalBytes(reader, tables, uses, "");
        byte[] scalar = Encoding.UTF8.GetBytes(reader.Write());
        Require(scalar.Length <= MaxReaderBytes, $"Reader exceeds {MaxReaderBytes} encoded bytes.");
        byte[] manifest = tables.Encode();
        var document = new byte[Header + scalar.Length + manifest.Length + Binding * uses.Length];
        BinaryPrimitives.WriteInt32LittleEndian(document, uses.Length);
        BinaryPrimitives.WriteInt32LittleEndian(document.AsSpan(4), scalar.Length);
        BinaryPrimitives.WriteInt32LittleEndian(document.AsSpan(8), manifest.Length);
        scalar.CopyTo(document, Header);
        manifest.CopyTo(document, Header + scalar.Length);
        var tail = document.AsSpan(Header + scalar.Length + manifest.Length);
        foreach (var use in uses)
        {
            Convert.FromHexString(use.Id).CopyTo(tail);
            Convert.FromHexString(use.TypeId).CopyTo(tail[32..]);
            tail = tail[Binding..];
        }
        return document;
    }

    public static ExternalBytes Read(ReadOnlySpan<byte> document, string approvedPin, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Require(document.Length is >= Header and <= MaxDocumentBytes, $"Expected {Header}..{MaxDocumentBytes} bytes.");
        var data = document.ToArray();
        Require(Hash(data) == approvedPin, "Unapproved external byte binding digest.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        int scalar = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int manifest = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        Require(count is >= 1 and <= MaxBindings, $"Expected 1..{MaxBindings} byte bindings.");
        Require(scalar is > 0 and <= MaxReaderBytes && manifest is >= 16 and <= FrozenManifest.MaxEncodedBytes,
            "Invalid scalar reader or manifest extent.");
        Require(data.Length == Header + scalar + manifest + count * Binding, "Wrong byte binding document length.");
        var source = data.AsSpan(Header, scalar);
        var reader = ScalarPlan.Read(source);
        Require(source.SequenceEqual(Encoding.UTF8.GetBytes(reader.Write())), "Noncanonical reader encoding.");
        // The independently supplied outer pin covers the exact manifest,
        // scalar bytes and occurrence order together.
        int at = Header + scalar;
        using var stream = new MemoryStream(data, at, manifest, writable: false);
        var tables = FrozenManifest.Read(stream, Hash(data.AsSpan(at, manifest)), token);
        var uses = new FrozenRef[count];
        var tail = data.AsSpan(at + manifest);
        for (int i = 0; i < count; i++, tail = tail[Binding..])
            uses[i] = new(Convert.ToHexStringLower(tail[..32]), Convert.ToHexStringLower(tail[32..64]));
        return new(reader, tables, uses, approvedPin);
    }

    public void Verify(Stream payload, CancellationToken token = default) => tables.Verify(payload, token);

    public Linked Load(Stream payload, ReadBudget budget, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(budget);
        if (budget.Storage == null || budget.MaxBindings < 0 || budget.MaxReferencedBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(budget));
        if (uses.Length > budget.MaxBindings || ReferencedBytes > budget.MaxReferencedBytes)
            throw new ResidencyException($"Reader needs {uses.Length} bindings and {ReferencedBytes} referenced bytes. " +
                $"Host permits {budget.MaxBindings} bindings and {budget.MaxReferencedBytes} referenced bytes.");
        return new(this, tables.Load(payload, budget.Storage, token));
    }

    public sealed class Linked
    {
        private readonly ExternalBytes owner;
        private readonly object[] arguments;
        private readonly int[] positions;
        private readonly PublishedByteHandle[] handles;

        internal Linked(ExternalBytes owner, FrozenManifest.Resident resident)
            : this(owner, key => new(key, resident.Resolve(key).BorrowForEvaluation())) { }

        internal Linked(ExternalBytes owner, Func<FrozenRef, PublishedByteHandle> resolve)
        {
            this.owner = owner;
            arguments = new object[owner.uses.Length + owner.IntegerCount];
            positions = new int[owner.IntegerCount];
            handles = new PublishedByteHandle[owner.uses.Length];
            var unique = new Dictionary<FrozenRef, PublishedByteHandle>();
            int slot = 0, dynamicSlot = 0;
            for (int i = 0; i < arguments.Length; i++)
            {
                if (owner.plan.InputLayout?.Leaves[i] == "int")
                {
                    positions[dynamicSlot++] = i;
                    continue;
                }
                var key = owner.uses[slot];
                if (!unique.TryGetValue(key, out var handle))
                    unique.Add(key, handle = resolve(key));
                handles[slot++] = handle;
                arguments[i] = handle.Boxed;
            }
        }

        public PublishedByteHandle Table(int ordinal) => (uint)ordinal < handles.Length
            ? handles[ordinal] : throw new ArgumentOutOfRangeException(nameof(ordinal));

        public object RunChecked(ReadOnlySpan<int> inputs, CancellationToken token = default) =>
            Invoke(inputs, false, token);

        public object Run(ReadOnlySpan<int> inputs, CancellationToken token = default) =>
            Invoke(inputs, true, token);

        private object Invoke(ReadOnlySpan<int> inputs, bool guided, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (inputs.Length != positions.Length)
                throw new ArgumentException($"Expected {positions.Length} integer arguments.", nameof(inputs));
            // Copy the small argument vector only. No host byte[] or writable
            // array can be supplied in a checked resource slot.
            var frame = positions.Length == 0 ? arguments : (object[])arguments.Clone();
            for (int i = 0; i < inputs.Length; i++) frame[positions[i]] = inputs[i];
            object first = owner.plan.Input == "bytes" ? frame[0] : frame;
            return ScalarRunner.ExecuteRead(owner.plan, first, guided, token);
        }
    }
}

public sealed class PublishedByteHandle
{
    public FrozenRef Identity { get; }
    public ByteWindow Bytes { get; }
    internal object Boxed { get; }

    internal PublishedByteHandle(FrozenRef identity, ReadOnlyMemory<byte> bytes)
    {
        Identity = identity;
        Bytes = new(bytes);
        Boxed = bytes;
    }
}

public readonly record struct Endpoint(int Distance, bool FromEnd = false);

public readonly struct ByteWindow
{
    private readonly ReadOnlyMemory<byte> data;
    internal ByteWindow(ReadOnlyMemory<byte> data) => this.data = data;
    public int Count => data.Length;
    public int ByteAt(int index) => ScalarRunner.DirectByteAt(data, index);
    public ByteWindow Slice(int offset, int length) => new(data.Slice(offset, length));
    public int Index(Endpoint index) => data.Slice(Offset(index), 1).Span[0];

    private int Offset(Endpoint point) => (uint)point.Distance > Count ? -1 :
        point.FromEnd ? Count - point.Distance : point.Distance;

    public ByteWindow Range(Endpoint? first = null, Endpoint? last = null)
    {
        int start = first is { } a ? Offset(a) : 0;
        int end = last is { } b ? Offset(b) : Count;
        return Slice(start, end - start);
    }

    // Explicit publication is the only copy. Reject before allocating.
    public byte[] Retain()
    {
        if (Count > Bcl.MaxUnits) throw new InvalidDataException($"Value exceeds {Bcl.MaxUnits} units.");
        return data.ToArray();
    }
}
