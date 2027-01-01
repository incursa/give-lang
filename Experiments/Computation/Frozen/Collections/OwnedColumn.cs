// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;

namespace Monad.Computation.Frozen;

/// <summary>One inline GIVECOL1 array of an exact scalar type. Inputs are
/// untrusted at each call. Results never share mutable storage with them.</summary>
public static partial class OwnedColumn
{
    private const int Header = FrozenCollection.Header;
    private const int Limit = TextConstants.MaxBodyBytes;

    public static byte[] Empty(string port)
    {
        var schema = FrozenCollectionSchema.Array(FrozenShape.Scalar(port));
        var data = new byte[Header];
        FrozenCollection.Magic.CopyTo(data);
        Convert.FromHexString(schema.TypeId).CopyTo(data, 8);
        return data;
    }

    public static int Count(string port, byte[] data, Action<long>? charge = null) =>
        Scan(port, data, null, charge).Count;

    /// <summary>Validate one immutable int column and detach all its rows.
    /// This is an inspection API. It grants no trust to later runtime inputs.</summary>
    public static int[] ReadInt32(ByteConstant data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var input = Scan("int", data.ToArray(), null, null);
        var values = new int[input.Count];
        for (int i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadInt32LittleEndian(input.Data.AsSpan(Header + i * sizeof(int)));
        return values;
    }

    public static object Get(string port, byte[] data, int index, Action<long>? charge = null)
    {
        var input = Scan(port, data, index, charge);
        var cell = input.Data.AsSpan(input.Start, input.End - input.Start);
        if (Integral.Integer(port))
        {
            // Only this word needs to be privately owned during decoding.
            Span<byte> word = stackalloc byte[sizeof(ulong)];
            cell.CopyTo(word);
            return ValueCodec.Read(word[..cell.Length], input.Shape);
        }
        if (port is "bytes" or "text" or "lines") Debit(charge, cell.Length - 4);
        return ValueCodec.Read(cell, input.Shape);
    }

    public static byte[] Append(string port, byte[] data, object value, Action<long>? charge = null) =>
        Replace(Scan(port, data, null, charge), value, true, charge);

    public static byte[] Set(string port, byte[] data, int index, object value, Action<long>? charge = null) =>
        Replace(Scan(port, data, index, charge), value, false, charge);

    private readonly record struct Window(FrozenShape Shape, byte[] TypeId, byte[] Data, int Count, int Start, int End,
        bool PrivateSnapshot);

    private static Window Scan(string port, byte[] data, int? index, Action<long>? charge)
    {
        if (data == null || data.GetType() != typeof(byte[]) || data.Length is < Header or > Limit)
            throw new InvalidDataException("Invalid inline column extent.");
        var shape = FrozenShape.Scalar(port);
        Debit(charge, data.Length);
        // Every integer bit pattern is legal. Its shape depends only on a
        // private header and the immutable array length. Constrained and
        // variable cells still need a stable snapshot for the entire scan.
        bool integer = Integral.Integer(port);
        if (!integer) data = (byte[])data.Clone();
        Span<byte> header = stackalloc byte[Header];
        data.AsSpan(0, Header).CopyTo(header);
        var typeId = Convert.FromHexString(FrozenCollectionSchema.Array(shape).TypeId);
        if (!header[..8].SequenceEqual(FrozenCollection.Magic) || !header[8..40].SequenceEqual(typeId))
            throw new InvalidDataException("Expected an array of the requested scalar type.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[40..]);
        FrozenCollectionLimits.CheckFormat(count, data.Length);
        int start = data.Length, end = start, at = Header;
        int width = integer ? ValueCodec.Width(port) : 0;
        if (integer)
        {
            at = checked(Header + count * width);
            if (at > data.Length) throw new InvalidDataException("Truncated frozen value.");
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                int before = at;
                ValueCodec.Scan(data, ref at, shape);
                if (i == index) (start, end) = (before, at);
            }
        }
        if (at != data.Length) throw new InvalidDataException("Trailing column data.");
        if (index is int n)
        {
            if (n < 0 || n >= count) throw new ArgumentOutOfRangeException(nameof(index));
            if (integer)
            {
                start = checked(Header + n * width);
                end = checked(start + width);
            }
        }
        return new(shape, typeId, data, count, start, end, PrivateSnapshot: !integer);
    }

    private static byte[] Replace(Window input, object value, bool append, Action<long>? charge)
    {
        int count = input.Count + (append ? 1 : 0);
        int keep = input.Data.Length - (input.End - input.Start);
        int size = CheckItem(input.Shape.Port, ref value, keep, count, charge);
        // A later debit can mutate the caller's array. Preserve the accepted
        // payload before invoking it, and always reconstruct the checked header.
        var source = charge != null && !input.PrivateSnapshot ? (byte[])input.Data.Clone() : input.Data;
        Debit(charge, keep + size);
        // Same-width replacement may consume a private snapshot. An unmetered
        // integer input still belongs to the caller and must never be reused.
        bool reuse = source.Length == keep + size && (input.PrivateSnapshot || source != input.Data);
        var result = reuse ? source : new byte[keep + size];
        FrozenCollection.Magic.CopyTo(result);
        input.TypeId.CopyTo(result, 8);
        if (!reuse) source.AsSpan(Header, input.Start - Header).CopyTo(result.AsSpan(Header));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(40), count);
        var cell = result.AsSpan(input.Start, size);
        WriteItem(cell, value);
        if (!reuse) source.AsSpan(input.End).CopyTo(result.AsSpan(input.Start + size));
        return result;
    }

    private static int CheckItem(string port, ref object value, int keep, int count, Action<long>? charge)
    {
        int room = Limit - keep;
        int size;
        switch (port, value)
        {
            case ("bytes", byte[] bytes) when bytes.GetType() == typeof(byte[]):
                size = Extent(bytes.Length, room);
                Debit(charge, bytes.Length);
                if (charge != null) value = bytes.Clone();
                break;
            case ("text", string text):
                size = TextSize(text, room, charge);
                break;
            case ("lines", string[] lines) when lines.Length <= LineConstants.MaxItems:
                size = Extent(4 * lines.Length, room);
                Debit(charge, size - 4);
                var items = (string[])lines.Clone();
                value = items;
                size = 4;
                foreach (var line in items) size += TextSize(line, room - size, charge);
                break;
            case ("bool", bool) or ("int", int) or ("long", long):
            case (_, _) when Integral.ExtendedType(value) == port:
                size = ValueCodec.Width(port);
                break;
            default: throw new InvalidDataException("Wrong or oversized column element.");
        }
        if (size > room || count > FrozenCollectionLimits.MaxCount)
            throw new InvalidDataException("Inline column too large.");
        return size;
    }

    private static void WriteItem(Span<byte> cell, object value)
    {
        switch (value)
        {
            case byte[] bytes:
                BinaryPrimitives.WriteInt32LittleEndian(cell, bytes.Length);
                bytes.CopyTo(cell[4..]);
                break;
            case string text:
                WriteText(cell, text);
                break;
            case string[] lines:
                BinaryPrimitives.WriteInt32LittleEndian(cell, cell.Length - 4);
                int at = 4;
                foreach (var line in lines) at += WriteText(cell[at..], line);
                break;
            default:
                Span<byte> word = stackalloc byte[sizeof(ulong)];
                ValueCodec.WriteWord(word, value);
                word[..cell.Length].CopyTo(cell);
                break;
        }
    }

    private static int Extent(int length, int room) => length <= room - 4
        ? length + 4 : throw new InvalidDataException("Inline column too large.");

    private static int TextSize(string text, int room, Action<long>? charge)
    {
        if (text == null) throw new InvalidDataException("Expected a string in a column.");
        // Every UTF-16 unit needs at least one UTF-8 byte. Reject an
        // impossible lower bound before walking an untrusted host string.
        Extent(text.Length, room);
        Debit(charge, 2L * text.Length);
        return Extent(TextConstants.Add(0, text, 0), room);
    }

    // Only called with immutable strings already checked by TextConstants.
    private static int WriteText(Span<byte> target, string text)
    {
        int length = Encoding.UTF8.GetBytes(text, target[4..]);
        BinaryPrimitives.WriteInt32LittleEndian(target, length);
        return length + 4;
    }

    private static void Debit(Action<long>? charge, long bytes)
    {
        if (bytes > 0) charge?.Invoke(bytes);
    }
}
