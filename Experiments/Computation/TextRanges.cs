// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Computation;

/// <summary>Half-open ranges of Unicode scalars in a validated Give string.</summary>
public static class TextRanges
{
    public static string Slice(string text, int first, int limit)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (first < 0 || first > limit) throw new ArgumentOutOfRangeException(nameof(first));
        // UTF-16 length is only an upper bound. Walk once, stopping at
        // the exclusive limit. Never split a surrogate pair or count bytes.
        if (limit > text.Length) throw new ArgumentOutOfRangeException(nameof(limit));
        int start = 0, end = 0;
        var scalars = text.EnumerateRunes();
        for (int i = 0; i < limit; i++)
        {
            if (!scalars.MoveNext()) throw new ArgumentOutOfRangeException(nameof(limit));
            end += scalars.Current.Utf16SequenceLength;
            if (i < first) start = end;
        }
        return text[start..end];
    }
}
