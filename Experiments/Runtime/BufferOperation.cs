// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Numerics;

namespace Monad.Runtime;

/// <summary>Borrow the input and write a prefix of destination. Return the number of bytes written.</summary>
public delegate int BufferKernel(ReadOnlySpan<byte> input, Span<byte> destination);

/// <summary>Inspect a borrowed projection synchronously. Nonzero means true.</summary>
public delegate int BufferDecision(ReadOnlySpan<byte> projection);

/// <summary>Consume the borrowed payload synchronously and return the receipt.</summary>
public delegate int BufferCommit(int tag, ReadOnlySpan<byte> payload);

/// <summary>A kernel with an upper bound on the number of output bytes per input.</summary>
public sealed record BufferOperation(int FixedBytes, int Numerator, int Denominator, BufferKernel Invoke)
{
    public int Bound(int length)
    {
        if (length < 0 || FixedBytes < 0 || Numerator < 0 || Denominator < 1 || Invoke is null)
            throw new InvalidDataException("Invalid buffer operation or input length.");

        // Widen before multiplication. Even the largest two Int32 factors,
        // ceiling adjustment and fixed term fit together in a signed Int64.
        long bound = FixedBytes + ((long)length * Numerator + Denominator - 1) / Denominator;
        if (bound > int.MaxValue) throw new InvalidDataException("Buffer bound exceeds Int32.");
        return (int)bound;
    }
}

/// <summary>Single owner of an exact-length temporary buffer. Finish all borrows before disposal.</summary>
public sealed class BufferLease : IDisposable
{
    private readonly int length;
    private byte[]? buffer;

    /// <summary>Actual storage capacity in bytes, retained as metadata after disposal.</summary>
    public int Capacity { get; }

    /// <summary>Reserve this many bytes before renting. A larger pool bucket is rejected.</summary>
    public static int Charge(int length)
    {
        if (length is < 0 or > 64 * 1024 * 1024)
            throw new InvalidDataException("Buffer length must be between zero and 64 MiB.");
        return length == 0 ? 0 : (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, length));
    }

    public static BufferLease Rent(int length) => new(length);

    private BufferLease(int length)
    {
        int charge = Charge(length);
        this.length = length;
        if (length == 0)
        {
            buffer = [];
            return;
        }

        var rented = ArrayPool<byte>.Shared.Rent(length);
        if (rented.Length > charge || rented.Length < length)
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            throw new InvalidDataException("Pool capacity is outside the reserved range.");
        }

        // Other users of the shared pool may return dirty arrays.
        rented.AsSpan(0, length).Clear();
        buffer = rented;
        Capacity = rented.Length;
    }

    public Span<byte> Span
    {
        get
        {
            var current = Volatile.Read(ref buffer);
            ObjectDisposedException.ThrowIf(current is null, this);
            return current.AsSpan(0, length);
        }
    }

    public void Dispose()
    {
        var rented = Interlocked.Exchange(ref buffer, null);
        if (rented is { Length: > 0 }) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
    }
}
