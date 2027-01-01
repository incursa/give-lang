// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

public delegate int DecodeRecord(ReadOnlySpan<byte> record);

/// <summary>Host attestation. Boundaries are total and pure. Decode may reject malformed
/// records. Every callback is synchronous and borrows its argument only while executing.</summary>
public sealed record RecordSource(string Reset, string Cut, int Minimum, string Decoder,
    PrefixLength NextRegion, PrefixLength NextRecord, DecodeRecord Decode)
{
    /// <summary>Absolute origin for diagnostics over a slice of a larger input.</summary>
    public long ByteOrigin { get; init; }

    public void Validate(string reset, string cut, int minimum, string decoder)
    {
        if (Reset != reset || Cut != cut || Minimum != minimum || Decoder != decoder ||
            NextRegion == null || NextRecord == null || Decode == null)
            throw new InvalidDataException("Record provider does not match pipeline.");
    }

    public RecordCursor Open(byte[] input, RangeOptions options, CancellationToken token,
        string reset, string cut, int minimum, string decoder)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ByteOrigin < 0 || ByteOrigin > long.MaxValue - input.Length)
            throw new InvalidDataException("Invalid record byte origin.");
        Validate(reset, cut, minimum, decoder);
        var slices = RangeExecution.Split(input, NextRegion, NextRecord, minimum, options, token);
        token.ThrowIfCancellationRequested();
        return new(input, slices.GetEnumerator(), Decode, token, ByteOrigin);
    }
}

/// <summary>Single-owner cursor. Dispose on early exit to release the current index batch.</summary>
public sealed class RecordCursor : IDisposable
{
    private readonly byte[] input;
    private readonly IEnumerator<ByteSlice> slices;
    private readonly DecodeRecord decode;
    private readonly CancellationToken token;
    private readonly long origin;

    internal RecordCursor(byte[] input, IEnumerator<ByteSlice> slices, DecodeRecord decode, CancellationToken token, long origin) =>
        (this.input, this.slices, this.decode, this.token, this.origin) = (input, slices, decode, token, origin);

    private bool disposed;
    public bool Read(out int value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        try { return ReadNext(out value); }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool ReadNext(out int value)
    {
        token.ThrowIfCancellationRequested();
        if (!slices.MoveNext())
        {
            value = 0;
            return false;
        }
        var item = slices.Current;
        try { value = decode(input.AsSpan(item.Offset, item.Length)); }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"At byte {origin + item.Offset}: {error.Message}", error);
        }
        token.ThrowIfCancellationRequested();
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        slices.Dispose();
    }
}
