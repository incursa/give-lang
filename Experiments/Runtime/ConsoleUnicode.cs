// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.Runtime;

/// <summary>Unicode 17 extended graphemes and Give's deterministic single-line
/// terminal cell estimate. No dependency on a machine's globalization mode.</summary>
internal static class ConsoleUnicode
{
    // Pairs of start scalar and packed properties, shared with the browser.
    private static readonly int[] Ranges = Load();
    private static int[] Load()
    {
        using var source = typeof(ConsoleUnicode).Assembly.GetManifestResourceStream("Give.Console.unicode17")!;
        using var doc = JsonDocument.Parse(source);
        return doc.RootElement.EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    private static int Properties(int scalar)
    {
        int lo = 0, hi = Ranges.Length / 2;
        while (hi - lo > 1)
        {
            int mid = (hi + lo) / 2;
            if (Ranges[2 * mid] <= scalar) lo = mid;
            else hi = mid;
        }
        return Ranges[2 * lo + 1];
    }

    // Numeric group values match ICU's U_GCB_* and U_INCB_*.
    private const int Control = 1, Cr = 2, Extend = 3, L = 4, Lf = 5, Lv = 6, Lvt = 7,
        T = 8, V = 9, Spacing = 10, Prepend = 11, Regional = 12, Zwj = 17;
    private const int Pictograph = 128, Wide = 256, Presentation = 512, Zero = 1024, Emoji = 2048;

    private struct Cluster
    {
        private int last, regional, indic;
        private bool pictograph, joined, emoji, visible, wide, presentation;
        public readonly int Cells => !visible ? 0 : wide || presentation ? 2 : 1;

        // GB3..GB13. Only a bounded suffix of the cluster affects the next boundary.
        public readonly bool Continues(int flags)
        {
            int g = flags & 31;
            if (last == Cr && g == Lf) return true;
            if (last is Control or Cr or Lf || g is Control or Cr or Lf) return false;
            return last == L && g is L or V or Lv or Lvt ||
                last is Lv or V && g is V or T || last is Lvt or T && g == T ||
                g is Extend or Zwj or Spacing || last == Prepend ||
                indic == 3 && ((flags >> 5) & 3) == 1 ||
                joined && (flags & Pictograph) != 0 || regional == 1 && g == Regional;
        }

        public void Add(int cp, int flags)
        {
            last = flags & 31;
            regional = last == Regional ? regional + 1 : 0;
            indic = ((flags >> 5) & 3) switch { 1 => 1, 2 => indic, 3 when indic != 0 => 3, _ => 0 };
            joined = last == Zwj && pictograph;
            pictograph = (flags & Pictograph) != 0 || last == Extend && pictograph;
            if ((flags & Zero) == 0)
            {
                visible = true;
                wide |= (flags & Wide) != 0;
                presentation |= (flags & Presentation) != 0;
            }
            if (emoji && cp is 0xfe0f or 0x20e3) presentation = true;
            if (cp == 0xfe0e) presentation = false;
            emoji |= (flags & Emoji) != 0;
        }
    }

    public static int GraphemeCount(string text) => Scan(text, null, false).Count;
    public static int DisplayWidth(string text) => Scan(text, null, true).Width;
    public static string GraphemeAt(string text, int index) =>
        Scan(text, index, false).Value ?? throw new ArgumentOutOfRangeException(nameof(index));

    private static (int Count, int Width, string? Value) Scan(string text, int? index, bool measure)
    {
        Library.Validate(text);
        int start = 0, offset = 0, count = 0, width = 0;
        Cluster state = default;
        foreach (var rune in text.EnumerateRunes())
        {
            int cp = rune.Value, flags = Properties(cp);
            if (measure && cp is < 32 or >= 127 and <= 159)
                throw new InvalidDataException("DisplayWidth expects one line without control characters.");
            if (offset != 0 && !state.Continues(flags))
            {
                if (index == count) return (count, width, text[start..offset]);
                count++;
                width += state.Cells;
                start = offset;
                state = default;
            }
            state.Add(cp, flags);
            offset += rune.Utf16SequenceLength;
        }
        if (offset == 0) return (0, 0, null);
        return (count + 1, width + state.Cells, index == count ? text[start..] : null);
    }
}
