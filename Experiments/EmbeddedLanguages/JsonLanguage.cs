// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Monad.EmbeddedLanguages;

/// <summary>Check JSON structure without evaluating a Give expression.</summary>
public sealed class JsonLanguage : IEmbeddedLanguage
{
    public string Id => "json";

    public Issue? Inspect(ImmutableArray<Fragment> parts) => InspectCore(parts, true);

    private static Issue? InspectCore(ImmutableArray<Fragment> parts, bool suggest)
    {
        var text = new StringBuilder();
        var starts = new int[parts.Length];
        var holes = new Queue<(int Index, int Start, int End)>();
        int size = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            starts[i] = text.Length;
            if (part.Text is { } literal)
            {
                text.Append(literal);
                size += Encoding.UTF8.GetByteCount(literal);
                continue;
            }
            string? example = part.HoleType switch { "int" or "long" => "1", "bool" => "true", _ => null };
            if (example == null)
                return new("JSON002", "Text interpolation does not escape JSON. Use a serializer for a dynamic value.",
                    i, 0, 0);
            holes.Enqueue((i, size, size + example.Length));
            size += example.Length;
            text.Append(example);
        }
        byte[] data = Encoding.UTF8.GetBytes(text.ToString());
        // A complete nesting level consumes at least one byte. Avoid
        // diagnosing a valid 65th level as a syntax error at the reader's
        // default depth. Input size is already bounded by the Give snapshot.
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = Math.Max(1, data.Length) });
        try
        {
            while (reader.Read())
            {
                if (!holes.TryPeek(out var hole) || reader.BytesConsumed <= hole.Start) continue;
                // A prefix, suffix, property name or quoted interpolation
                // would make the marker only part of the actual JSON token.
                if (reader.TokenStartIndex != hole.Start || reader.BytesConsumed != hole.End ||
                    reader.TokenType is not (JsonTokenType.True or JsonTokenType.Number))
                    return WholeValue(hole.Index);
                holes.Dequeue();
            }
            return null;
        }
        catch (JsonException ex)
        {
            if (ex.LineNumber is not long line || ex.BytePositionInLine is not long column) return null;
            // Utf8JsonReader counts a line on LF, including in CRLF. Give may
            // have different line endings, or the LF may itself be an escape.
            int pos = 0;
            while (pos < data.Length && line > 0)
                if (data[pos++] == '\n') line--;
            if (line != 0 || column > data.Length - pos) return null;
            pos += (int)column;
            while (pos > 0 && pos < data.Length && (data[pos] & 0xc0) == 0x80) pos--;
            if (holes.TryPeek(out var hole) && pos >= hole.Start && pos < hole.End)
                return WholeValue(hole.Index);

            if (suggest && pos < data.Length && data[pos] is (byte)'}' or (byte)']')
            {
                int comma = pos - 1;
                while (comma >= 0 && data[comma] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') comma--;
                if (comma >= 0 && data[comma] == ',' && At(comma, true) is { } fix)
                {
                    // Only offer an exact, one-fragment edit which fixes the
                    // entire document, including the remaining typed holes.
                    var original = parts[fix.Part].Text!;
                    var changed = parts.SetItem(fix.Part, new(original.Remove(fix.Offset, 1), null));
                    if (InspectCore(changed, false) == null) return fix;
                }
            }
            return At(pos, false);
        }

        Issue? At(int pos, bool comma)
        {
            int offset = Encoding.UTF8.GetCharCount(data.AsSpan(0, pos));
            int i = parts.Length - 1;
            while (i > 0 && starts[i] > offset) i--;
            if (i < 0) return null;
            if (parts[i].Text is not { } literal) return WholeValue(i);
            int col = offset - starts[i];
            int width = col == literal.Length ? 0 : char.IsSurrogatePair(literal, col) ? 2 : 1;
            return comma ? new("JSON003", "Remove the trailing comma before the closing delimiter.", i, col, 1, true)
                         : new("JSON001", width == 0 ? "Expected a complete JSON value." :
                            "Unexpected JSON syntax. Check the value, quotes and delimiters here.", i, col, width);
        }
    }

    private static Issue WholeValue(int i) =>
        new("JSON004", "Place this interpolation in a complete JSON value position.", i, 0, 0);
}
