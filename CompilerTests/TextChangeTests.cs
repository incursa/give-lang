// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class TextChangeTests
{
    public static void Test()
    {
        Coordinates();
        Batches();
        InvalidChanges();
        Differential();
    }

    private static void Coordinates()
    {
        var source = new SourceText("a\r\n\n\t\U00010400\r");
        // The LF of CRLF, the next empty line, both surrogate halves, and the final empty line.
        Equal(2, source.GetOffset(0, 2));
        Equal(3, source.GetOffset(1, 0));
        Equal(5, source.GetOffset(2, 1));
        Equal(6, source.GetOffset(2, 2));
        Equal(8, source.GetOffset(3, 0));
        RoundTrip(source);
        Equal(0, new SourceText("").GetOffset(0, 0));

        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(-1, 0));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(4, 0));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(int.MaxValue, 0));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(0, -1));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(0, 3));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(1, 1));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(2, int.MaxValue));
        Throws<ArgumentOutOfRangeException>(() => source.GetOffset(3, 1));
    }

    private static void Batches()
    {
        var source = new SourceText("abcd", "example.msf");
        int iterations = 0;
        IEnumerable<TextChange> Edits()
        {
            if (++iterations > 1) throw new InvalidOperationException("Batch enumerated twice");
            yield return new(new(0, 0), "prefix");
            yield return new(new(1, 0), "1");
            yield return new(new(1, 0), "2");
            yield return new(new(1, 2), "X");
            yield return new(new(3, 1), "");
            yield return new(new(4, 0), "!");
        }

        var edited = source.WithChanges(Edits());
        Equal("prefixa12X!", edited.Text);
        Equal(source.Path, edited.Path);
        Equal("abcd", source.Text);
        var copy = source.WithChanges([]);
        Equal(false, ReferenceEquals(source, copy));
        Equal(source.Text, copy.Text);
        Equal(source.Path, copy.Path);
        Equal("", source.WithChanges([new(new(0, 4), "")]).Text);
        Equal("ab", new SourceText("").WithChanges([new(default, "a"), new(default, "b")]).Text);

        var joined = new SourceText("a\rX\nb").WithChanges([new(new(2, 1), "")]);
        Equal("a\r\nb", joined.Text);
        Equal((1, 0), joined.GetLinePosition(3));
        var split = joined.WithChanges([new(new(2, 0), "x")]);
        Equal("a\rx\nb", split.Text);
        Equal((2, 0), split.GetLinePosition(4));
        Equal("example.msf(2,1): error MS1001: bad\nZ\n^",
            edited.WithChanges([new(new(0, edited.Text.Length), "\r\nZ")]).Format(new("MS1001", "bad", new(2, 1))));

        var pair = new SourceText("\U00010400");
        var halves = pair.WithChanges([new(new(1, 0), "\n")]);
        Equal("\ud801\n\udc00", halves.Text);
        Equal(pair.Text, halves.WithChanges([new(new(1, 1), "")]).Text);
        RoundTrip(halves);
    }

    private static void InvalidChanges()
    {
        var source = new SourceText("abcd");
        Throws<ArgumentNullException>(() => source.WithChanges(null!));
        Throws<ArgumentException>(() => source.WithChanges([default]));
        Throws<ArgumentOutOfRangeException>(() => source.WithChanges([new(new(4, 1), "")]));
        // Earlier inserts cannot make an out-of-bounds original offset valid.
        Throws<ArgumentOutOfRangeException>(() => source.WithChanges([new(default, "prefix"), new(new(5, 0), "x")]));
        Throws<ArgumentOutOfRangeException>(() => source.WithChanges([new(new(int.MaxValue, 0), "")]));
        Throws<ArgumentException>(() => source.WithChanges([new(new(3, 0), "a"), new(new(0, 1), "b")]));
        Throws<ArgumentException>(() => source.WithChanges([new(new(0, 2), "a"), new(new(1, 2), "b")]));
        Throws<ArgumentException>(() => source.WithChanges([new(new(1, 2), ""), new(new(1, 0), "x")]));
        Throws<ArgumentException>(() => source.WithChanges([new(new(0, 3), ""), new(new(2, 0), "")]));

        // Shared payloads exceed the offset range without allocating a huge input.
        var insertion = new TextChange(default, new string('x', 65536));
        Throws<ArgumentOutOfRangeException>(() => source.WithChanges(Enumerable.Repeat(insertion, 32768)));
        Equal("abcd", source.Text);
    }

    private static void Differential()
    {
        var random = new Random(1803);
        const string units = "abc\r\n\t\0\ud801\udc00";
        string Generate(int length) =>
            new(Enumerable.Range(0, length).Select(_ => units[random.Next(units.Length)]).ToArray());

        for (int sample = 0; sample < 512; sample++)
        {
            var source = new SourceText(Generate(random.Next(64)));
            var edits = new List<TextChange>();
            int cursor = 0, count = random.Next(12);
            for (int i = 0; i < count; i++)
            {
                int start = random.Next(cursor, source.Text.Length + 1);
                cursor = random.Next(start, source.Text.Length + 1);
                edits.Add(new(TextSpan.FromBounds(start, cursor), Generate(random.Next(8))));
            }

            // Work backwards so later mutations never move an earlier original offset.
            string expected = source.Text;
            for (int i = edits.Count - 1; i >= 0; i--)
            {
                var edit = edits[i];
                expected = expected.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.NewText);
            }
            var result = source.WithChanges(edits);
            Equal(expected, result.Text);
            RoundTrip(result);
        }
    }

    private static void RoundTrip(SourceText source)
    {
        for (int i = 0; i <= source.Text.Length; i++)
        {
            var (line, column) = source.GetLinePosition(i);
            Equal(i, source.GetOffset(line, column));
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
