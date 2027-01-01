// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using Monad.Computation;

namespace Monad.MapExecution;

// One execution owns this small working set. Reference identity avoids
// comparing long equal strings and keeps the cache independent of locale.
// A new invocation starts cold. No source or output is stored in the plan.
internal sealed class TextIndexes
{
    private readonly TextIndex?[] entries = new TextIndex?[4];

    internal TextIndex Get(string text) => Find(text) ?? Add(new TextIndex(text));

    internal string Resolve(TextPieces value, CancellationToken token, TextConstruction? counts)
    {
        token.ThrowIfCancellationRequested();
        return (Find(value) ?? Add(new TextIndex(value.Flatten(token, counts), value))).Text;
    }

    private TextIndex? Find(object key)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            var current = entries[i];
            if (current == null) break;
            if (!current.Matches(key)) continue;
            for (int j = i; j > 0; j--) entries[j] = entries[j - 1];
            entries[0] = current;
            return current;
        }
        return null;
    }

    private TextIndex Add(TextIndex value)
    {
        for (int i = entries.Length - 1; i > 0; i--) entries[i] = entries[i - 1];
        return entries[0] = value;
    }
}

// Text ports are already validated immutable UTF-16. Keep the last position
// and a sparse directory for the portion visited so far. A forward traversal
// never has to decode a prefix again. Revisiting a position is bounded by
// one page. Merely asking for the first scalar doesn't read the suffix.
internal sealed class TextIndex(string text, TextPieces? source = null)
{
    private const int Page = 64;
    private List<int>? ends;
    private int position, offset, furthest, extent;
    private int? bytes;
    private int lastIndex = -1, lastValue, lastStart;
    // Keep the flattened text for position lookups. The original
    // concatenation is only an identity key while its caller needs it.
    private readonly WeakReference<TextPieces>? origin = source == null ? null : new(source);
    internal bool Matches(object key) => ReferenceEquals(text, key) ||
        (key is TextPieces && origin?.TryGetTarget(out var parts) == true && ReferenceEquals(parts, key));
    internal string Text => text;
    internal int Utf8Bytes => bytes ??= Encoding.UTF8.GetByteCount(text);
    internal int Pages => ends?.Count ?? 0;
    internal long Scanned { get; private set; }
    internal int Measured { get; private set; }

    private void Advance()
    {
        offset += char.IsHighSurrogate(text[offset]) ? 2 : 1;
        position++;
        Scanned++;
        if (position <= furthest) return;
        furthest = position;
        extent = offset;
        if (position % Page == 0) (ends ??= []).Add(offset);
    }

    private int Seek(int index, CancellationToken token)
    {
        if ((uint)index > (uint)text.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (index >= furthest)
        {
            position = furthest;
            offset = extent;
        }
        else if (index < position || index / Page != position / Page)
        {
            int page = index / Page;
            position = page * Page;
            offset = page == 0 ? 0 : ends![page - 1];
        }
        while (position < index)
        {
            if ((position & 1023) == 0) token.ThrowIfCancellationRequested();
            if (offset == text.Length) throw new ArgumentOutOfRangeException(nameof(index));
            Advance();
        }
        return offset;
    }

    internal int Count(CancellationToken token) => CountForAdmission(token, long.MaxValue);

    // Once another visit would exceed the quota, the existence of a
    // suffix is enough to refuse it. Do not decode the denied character.
    internal int CountForAdmission(CancellationToken token, long limit)
    {
        token.ThrowIfCancellationRequested();
        if (extent == text.Length) return furthest;
        position = furthest;
        offset = extent;
        while (offset < text.Length)
        {
            if (position >= limit) return position + 1;
            if ((position & 1023) == 0) token.ThrowIfCancellationRequested();
            Advance();
        }
        return position;
    }

    internal int At(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A peek and the following read commonly request the same scalar.
        if (index >= 0 && index == lastIndex) return lastValue;
        // A deferred projection can ask for each preceding scalar in
        // turn. Its start is one or two units before the last lookup,
        // even if a slice or a count has since moved the forward scan.
        if (index >= 0 && index == lastIndex - 1)
        {
            offset = lastStart - 1;
            if (char.IsLowSurrogate(text[offset])) offset--;
            position = index;
        }
        else Seek(index, token);
        if (offset == text.Length) throw new ArgumentOutOfRangeException(nameof(index));
        lastValue = char.ConvertToUtf32(text, offset);
        lastStart = offset;
        lastIndex = index;
        Advance();
        return lastValue;
    }

    private (int Start, int End) Bounds(int first, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (first < 0 || first > limit) throw new ArgumentOutOfRangeException(nameof(first));
        if (limit > text.Length) throw new ArgumentOutOfRangeException(nameof(limit));
        int start = first == 0 ? 0 : Seek(first, token);
        return (start, first == limit ? start : Seek(limit, token));
    }

    internal string Slice(int first, int limit, CancellationToken token)
    {
        var (start, end) = Bounds(first, limit, token);
        return text[start..end];
    }

    internal TextWidth Measure(int first, int limit, CancellationToken token)
    {
        var (start, end) = Bounds(first, limit, token);
        Measured++;
        return new(end - start);
    }
}

// Only Length may observe this internal value. Never use an Activity alone
// as the key. An immutable step can participate in several different plans.
internal readonly record struct TextWidth(int Units)
{
    private static readonly ConditionalWeakTable<Plan, bool[]> widths = new();

    internal static bool OnlyLength(Plan body, int id) =>
        widths.GetValue(body, static plan =>
        {
            var result = new bool[plan.Steps.Length + 1];
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                if (a.Name == "CodePointRange" && a.Id != plan.Result)
                    result[a.Id] = true;
                if (a is { Name: "Length", Effect: Effect.Pure, Form: Form.Apply, Type: "int", Inputs.Length: 1 })
                    continue;
                foreach (int input in a.Inputs) result[input] = false;
            }
            return result;
        })[id];
}
