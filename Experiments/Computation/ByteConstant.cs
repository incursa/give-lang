// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Owned immutable octets. Public inputs and outputs never alias the stored bytes.</summary>
[JsonConverter(typeof(ByteConstant.Payload))]
public sealed class ByteConstant : IEquatable<ByteConstant>
{
    private readonly byte[] data;
    internal ReadOnlySpan<byte> Span => data;
    public int Length => data.Length;
    public byte this[int index] => data[index];
    public byte[] ToArray() => (byte[])data.Clone();

    public ByteConstant(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > TextConstants.MaxBodyBytes)
            throw new InvalidDataException($"Byte constant exceeds {TextConstants.MaxBodyBytes} bytes.");
        data = bytes.ToArray();
    }

    public bool Equals(ByteConstant? other) => other != null && data.AsSpan().SequenceEqual(other.data);
    public override bool Equals(object? obj) => obj is ByteConstant other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(data);
        return hash.ToHashCode();
    }

    // Charge literal bytes and UTF-8 payloads to the same existing budget.
    internal static int Total(long used) => used <= TextConstants.MaxPackageBytes ? (int)used :
        throw new InvalidDataException($"Combined byte and text constants require {used} bytes across definitions, exceeding {TextConstants.MaxPackageBytes} allowed bytes.");

    internal sealed class Payload : JsonConverter<ByteConstant>
    {
        public override bool HandleNull => true;
        public override ByteConstant Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { } encoded ||
                encoded.Length > (TextConstants.MaxBodyBytes + 2) / 3 * 4)
                throw new JsonException("Expected bounded Base64 for a byte constant.");
            byte[] value;
            try { value = Convert.FromBase64String(encoded); }
            catch (FormatException ex) { throw new JsonException("Invalid Base64 byte constant.", ex); }
            if (value.Length > TextConstants.MaxBodyBytes || Convert.ToBase64String(value) != encoded)
                throw new JsonException("Expected canonical Base64 for a byte constant.");
            return new(value);
        }

        public override void Write(Utf8JsonWriter writer, ByteConstant value, JsonSerializerOptions options) =>
            writer.WriteBase64StringValue(value.data);
    }
}
