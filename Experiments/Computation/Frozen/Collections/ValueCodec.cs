// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;

namespace Monad.Computation.Frozen;

internal static class ValueCodec
{
    internal const int MaxValue = 4 << 20;
    private const int MaxLeaf = TextConstants.MaxBodyBytes;

    // Fixed-width leaves have no length prefix. The layout fully determines
    // the sequence of leaves, even for nested records.
    internal static int Width(string port) => port switch
    {
        "bit" or "bool" => 1, "char" => 4, _ => Integral.Width(port) / 8
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Runtime text limits count UTF-16 units. A legal lookup can be wider
    // than every possible encoded key. Validate even a suffix past the cap.
    internal static bool OutsideKeyEncoding(FrozenShape shape, object key)
    {
        try
        {
            if (shape.Port == "text" && key is string text && text.Length <= MaxLeaf)
                return text.Length > MaxLeaf / 3 && StrictUtf8.GetByteCount(text) > MaxLeaf;
            if (shape.Port == "lines" && key is string[] lines && lines.Length <= LineConstants.MaxItems)
            {
                int units = 0, bytes = lines.Length * sizeof(int);
                foreach (var line in lines)
                {
                    if (line == null || line.Length > MaxLeaf - units)
                        throw new InvalidDataException("Invalid or oversized lines key.");
                    units += line.Length;
                    bytes += StrictUtf8.GetByteCount(line);
                }
                return bytes > MaxLeaf;
            }
            return false; // The normal writer enforces type and constructor limits.
        }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException("Invalid Unicode in frozen key.", error);
        }
    }

    // Callers check the scalar type and consume just its low bytes.
    internal static void WriteWord(Span<byte> word, object value)
    {
        if (value is bool flag)
        {
            word[0] = flag ? (byte)1 : (byte)0;
            return;
        }
        BinaryPrimitives.WriteUInt64LittleEndian(word, unchecked((ulong)Integral.Number(value)));
    }

    internal static void Write(MemoryStream output, FrozenShape shape, object value, int limit, int flushed = 0)
    {
        Span<byte> word = stackalloc byte[8];
        ReadOnlySpan<byte> data;
        switch (shape.Port, value)
        {
            case ("text", string text) when text.Length <= MaxLeaf:
                int length = TextConstants.Add(0, text, 0);
                Check(length + 4);
                data = Encoding.UTF8.GetBytes(text);
                break;
            case ("lines", string[] lines) when lines.Length <= LineConstants.MaxItems:
                data = LineConstants.Encode(lines).Span;
                break;
            case ("bytes", byte[] bytes) when bytes.GetType() == typeof(byte[]) && bytes.Length <= MaxLeaf:
                data = bytes;
                break;
            case (_, FrozenRow row) when row.Shape.TypeId == shape.TypeId:
                Check(row.Data.Length);
                output.Write(row.Data);
                return;
            case ("bool", bool) or ("int", int) or ("long", long):
            case (_, _) when Integral.ExtendedType(value) == shape.Port:
                int width = Width(shape.Port);
                Check(width);
                WriteWord(word, value);
                output.Write(word[..width]);
                return;
            default: throw new InvalidDataException("Wrong or oversized frozen value.");
        }
        Check(data.Length + 4);
        BinaryPrimitives.WriteInt32LittleEndian(word, data.Length);
        output.Write(word[..4]);
        output.Write(data);

        void Check(int length) => FrozenTableLimits.Check("encoded collection bytes", flushed + output.Length + length, limit);
    }

    // Scan every leaf before publication. No offsets, decoding instructions,
    // callbacks or validation flags are supplied by the payload.
    internal static void Scan(ReadOnlySpan<byte> data, ref int at, FrozenShape shape,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!shape.Fields.IsEmpty)
        {
            foreach (var field in shape.Fields) Scan(data, ref at, field.Type, token);
            return;
        }
        string port = shape.Port;
        if (port is "text" or "bytes" or "lines")
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(Take(data, ref at, 4));
            if (length is < 0 or > MaxLeaf) throw new InvalidDataException("Invalid frozen leaf extent.");
            var payload = Take(data, ref at, length);
            if (port == "text" && !Utf8.IsValid(payload)) throw new InvalidDataException("Invalid frozen UTF-8.");
            if (port == "lines") LineConstants.Validate(new ByteConstant(payload));
            return;
        }
        var word = Take(data, ref at, Width(port));
        if (port is "bool" or "bit" && word[0] > 1 ||
            port == "char" && !Rune.IsValid(BinaryPrimitives.ReadInt32LittleEndian(word)))
            throw new InvalidDataException("Noncanonical frozen scalar.");
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int at, int length)
    {
        if (length > data.Length - at) throw new InvalidDataException("Truncated frozen value.");
        var part = data.Slice(at, length);
        at += length;
        return part;
    }

    // Only used on verified, privately owned bytes. Array results are detached.
    internal static object Read(ReadOnlySpan<byte> data, FrozenShape shape)
    {
        int end = 0;
        Scan(data, ref end, shape);
        data = data[..end];
        if (!shape.Fields.IsEmpty) return new FrozenRow(shape, data.ToArray());
        return shape.Port switch
        {
            "text" => Encoding.UTF8.GetString(data[4..]),
            "bytes" => data[4..].ToArray(),
            "lines" => LineConstants.Decode(new ByteConstant(data[4..])),
            "bool" => data[0] != 0,
            "bit" => new Bit(data[0]),
            "char" => new Rune(BinaryPrimitives.ReadInt32LittleEndian(data)),
            "byte" => data[0],
            "sbyte" => unchecked((sbyte)data[0]),
            "short" => BinaryPrimitives.ReadInt16LittleEndian(data),
            "ushort" => BinaryPrimitives.ReadUInt16LittleEndian(data),
            "int" => BinaryPrimitives.ReadInt32LittleEndian(data),
            "uint" => BinaryPrimitives.ReadUInt32LittleEndian(data),
            "long" => BinaryPrimitives.ReadInt64LittleEndian(data),
            "ulong" => BinaryPrimitives.ReadUInt64LittleEndian(data),
            _ => throw new InvalidDataException("Unknown scalar type.")
        };
    }
}
