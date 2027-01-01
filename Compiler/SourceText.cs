// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.Compiler;

/// <summary>An immutable source snapshot. All offsets and columns count UTF-16 code units.</summary>
public sealed class SourceText
{
    private readonly int[] lineStarts;

    public string Text { get; }
    public string Path { get; }

    public SourceText(string text, string path = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);
        Text = text;
        Path = path;

        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            starts.Add(i + 1);
        }
        lineStarts = starts.ToArray();
    }

    /// <summary>Zero-based position including EOF. Both units of CRLF belong to the preceding line.</summary>
    public (int Line, int Column) GetLinePosition(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Text.Length);
        int line = Array.BinarySearch(lineStarts, offset);
        if (line < 0) line = ~line - 1;
        return (line, offset - lineStarts[line]);
    }

    /// <summary>Inverse of GetLinePosition. Only the final line includes the EOF position.</summary>
    public int GetOffset(int line, int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, lineStarts.Length);
        int start = lineStarts[line];
        int last = line + 1 < lineStarts.Length ? lineStarts[line + 1] - 1 : Text.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(column, last - start);
        return start + column;
    }

    /// <summary>
    /// Apply sorted, nonoverlapping edits in this snapshot's coordinates. Each start must be
    /// at or beyond the preceding end. Inserts at one offset keep their input order and must
    /// precede any replacement starting there. Even an empty batch produces a fresh snapshot.
    /// </summary>
    public SourceText WithChanges(IEnumerable<TextChange> changes) => WithChanges(changes, out _, default);

    internal SourceText WithChanges(IEnumerable<TextChange> changes, out List<TextChange> edits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        cancellationToken.ThrowIfCancellationRequested();

        // Enumerate once and validate the entire batch before allocating the result string.
        edits = [];
        int previousEnd = 0;
        long length = Text.Length;
        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (change.NewText is null)
                throw new ArgumentException("A replacement cannot be null.", nameof(changes));
            if (change.Span.End > Text.Length)
                throw new ArgumentOutOfRangeException(nameof(changes), "An edit extends beyond the source.");
            if (change.Span.Start < previousEnd)
                throw new ArgumentException("Edits must be sorted and nonoverlapping.", nameof(changes));
            edits.Add(change);
            previousEnd = change.Span.End;
            length += change.NewText.Length - change.Span.Length;
        }
        if (length > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(changes), "The result exceeds the UTF-16 offset range.");

        cancellationToken.ThrowIfCancellationRequested();
        string text = string.Create((int)length, (Text, edits), static (destination, state) =>
        {
            int cursor = 0;
            foreach (var edit in state.edits)
            {
                var gap = state.Text.AsSpan(cursor, edit.Span.Start - cursor);
                gap.CopyTo(destination);
                edit.NewText.AsSpan().CopyTo(destination[gap.Length..]);
                destination = destination[(gap.Length + edit.NewText.Length)..];
                cursor = edit.Span.End;
            }
            state.Text.AsSpan(cursor).CopyTo(destination);
        });
        return new SourceText(text, Path);
    }

    /// <summary>One-based header and the first affected line. The caret always marks at least one cell.</summary>
    public string Format(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var span = diagnostic.Span;
        if (span.End > Text.Length) throw new ArgumentOutOfRangeException(nameof(diagnostic));

        var (line, column) = GetLinePosition(span.Start);
        int start = lineStarts[line];
        int end = line + 1 < lineStarts.Length ? lineStarts[line + 1] : Text.Length;
        if (end > start && Text[end - 1] == '\n') end--;
        if (end > start && Text[end - 1] == '\r') end--;

        // Bound the work per diagnostic even for a file consisting of one long line.
        const int window = 160;
        int anchor = Math.Min(span.Start, end);
        int left = Math.Max(start, Math.Min(anchor - window / 2, end - window));
        int right = Math.Min(end, left + window);
        if (SplitsPair(left)) left--;
        if (SplitsPair(right)) right++;

        string header = string.Create(CultureInfo.InvariantCulture,
            $"{Path}({line + 1},{column + 1}): error {diagnostic.Code}: {diagnostic.Message}");
        var output = new StringBuilder(header.Length + 2 * (right - left) + 16);
        AppendVisible(output, header, 0, expandTabs: false);
        output.Append('\n');

        // Expand a partial scalar only for display. The header keeps the exact offset.
        int limit = Math.Min(span.End, right);
        if (SplitsPair(anchor)) anchor--;
        if (SplitsPair(limit)) limit++;
        if (left > start) output.Append("...");
        int indent = AppendVisible(output, Text.AsSpan(left, anchor - left), left > start ? 3 : 0);
        int after = AppendVisible(output, Text.AsSpan(anchor, limit - anchor), indent);
        AppendVisible(output, Text.AsSpan(limit, right - limit), after);
        if (right < end) output.Append("...");
        output.Append('\n').Append(' ', indent).Append('^').Append('~', Math.Max(0, after - indent - 1));
        return output.ToString();
    }

    private bool SplitsPair(int offset) =>
        offset > 0 && offset < Text.Length && char.IsSurrogatePair(Text, offset - 1);

    // Count each printable scalar once in the excerpt. Replace malformed
    // surrogates and make control characters visible instead of sending them to the terminal.
    private static int AppendVisible(StringBuilder output, ReadOnlySpan<char> text, int cells, bool expandTabs = true)
    {
        Span<char> buffer = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            if (expandTabs && rune.Value == '\t')
            {
                int spaces = 4 - cells % 4;
                output.Append(' ', spaces);
                cells += spaces;
            }
            else if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                     or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                string escape = rune.IsBmp ? $"\\u{rune.Value:X4}" : $"\\U{rune.Value:X8}";
                output.Append(escape);
                cells += escape.Length;
            }
            else
            {
                if (rune.IsBmp) output.Append((char)rune.Value);
                else output.Append(buffer[..rune.EncodeToUtf16(buffer)]);
                cells++;
            }
        }
        return cells;
    }
}
