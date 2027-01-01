// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Static storage is charged by occurrence in a definition, including
/// dormant code. Neither invocation count nor string interning changes it.</summary>
public static class TextConstants
{
    public const int MaxBodyBytes = 1 << 20;
    public const int MaxPackageBytes = 8 << 20;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static int Add(int used, string value, int slot)
    {
        int size;
        try { size = Utf8.GetByteCount(value); }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException($"Invalid Unicode at text slot {slot}, UTF-16 offset {error.Index}.", error);
        }
        long total = (long)used + size;
        if (used < 0 || total > MaxBodyBytes)
            throw new InvalidDataException($"Text slot {slot} adds {size} UTF-8 bytes, bringing this body to {total} of {MaxBodyBytes} allowed bytes.");
        return (int)total;
    }

    internal static int Total(long size) => size <= MaxPackageBytes ? (int)size :
        throw new InvalidDataException($"Text constants require {size} UTF-8 bytes across definitions, exceeding {MaxPackageBytes} allowed bytes.");

    // Omission is distinct from explicit null. Older documents have no text
    // member, and even an empty literal has an actual string payload.
    internal sealed class Payload : JsonConverter<string>
    {
        public override bool HandleNull => true;
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String ? reader.GetString()! :
                throw new JsonException("A text constant must contain a Unicode string.");
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
