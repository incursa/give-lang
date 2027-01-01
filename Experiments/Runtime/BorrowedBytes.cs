// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>A read-only byte view for one synchronous call. Copies and subslices
/// share the call's lifetime. Retain copies just this view for use after the call.</summary>
public readonly ref struct BorrowedBytes
{
    private readonly ReadOnlySpan<byte> bytes;
    private readonly Span<bool> active;

    private BorrowedBytes(ReadOnlySpan<byte> bytes, Span<bool> active)
    {
        this.bytes = bytes;
        this.active = active;
    }

    /// <summary>Borrow stable storage without copying. The caller owns the storage
    /// and must keep it unchanged until the callback finishes.</summary>
    public static TResult With<TResult>(ReadOnlySpan<byte> source, Func<BorrowedBytes, TResult> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        // One stack-local flag per invocation, shared even by empty slices.
        Span<bool> active = stackalloc bool[1];
        active[0] = true;
        try { return use(new BorrowedBytes(source, active)); }
        finally { active[0] = false; }
    }

    /// <summary>End this entire borrow early. Repeated calls are harmless.</summary>
    public void EndBorrow()
    {
        if (!active.IsEmpty) active[0] = false;
    }

    private ReadOnlySpan<byte> Live
    {
        get
        {
            if (active.IsEmpty || !active[0]) throw new ObjectDisposedException(nameof(BorrowedBytes));
            return bytes;
        }
    }

    public int Length => Live.Length;
    public byte this[int index] => Live[index];

    public BorrowedBytes Slice(int offset, int length) =>
        new(Live.Slice(offset, length), active);

    public OwnedBytes Retain() => new(Live);
}

/// <summary>An immutable snapshot independent of the original borrow.</summary>
public sealed class OwnedBytes
{
    private readonly byte[] bytes;

    internal OwnedBytes(ReadOnlySpan<byte> source) => bytes = source.ToArray();

    public int Length => bytes.Length;
    public byte this[int index] => bytes[index];
    public void CopyTo(Span<byte> destination) => bytes.AsSpan().CopyTo(destination);

    /// <summary>Start a fresh scope over the snapshot without another copy.</summary>
    public TResult With<TResult>(Func<BorrowedBytes, TResult> use) => BorrowedBytes.With(bytes, use);
}
