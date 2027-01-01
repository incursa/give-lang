// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>One stream item. The consumer owns disposal once the item is yielded.
/// Finish all reads before disposal. Length and capacity remain available afterwards.</summary>
public sealed class StreamInput : IDisposable
{
    // A single reference holds a borrowed byte[], an owned BufferLease,
    // or null after release. Both storage kinds are reference types.
    private object? storage;
    private int transferred;

    // A second consumer must never release the first consumer's active lease.
    internal StreamInput Take()
    {
        if (Interlocked.Exchange(ref transferred, 1) != 0 || Volatile.Read(ref storage) == null)
            throw new InvalidDataException("Expected a fresh, live stream input.");
        return this;
    }

    public int Length { get; }
    public int Capacity { get; }

    /// <summary>Snapshot the bytes in a pooled lease bounded by BufferLease.Charge.</summary>
    public static StreamInput Copy(ReadOnlySpan<byte> data) => new(data);

    /// <summary>Wrap the caller's array without copying. The caller must keep
    /// the bytes stable through disposal and retains ownership of the array.</summary>
    public static StreamInput Borrow(byte[] data) => new(data);

    private StreamInput(ReadOnlySpan<byte> data)
    {
        Length = data.Length;
        var lease = BufferLease.Rent(Length);
        Capacity = lease.Capacity;
        data.CopyTo(lease.Span);
        storage = lease;
    }

    private StreamInput(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        BufferLease.Charge(data.Length);
        Length = Capacity = data.Length;
        storage = data;
    }

    public ReadOnlySpan<byte> Span
    {
        get
        {
            var current = Volatile.Read(ref storage);
            ObjectDisposedException.ThrowIf(current is null, this);
            return current is BufferLease lease ? lease.Span : (byte[])current;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref storage, null) is BufferLease lease) lease.Dispose();
    }
}
