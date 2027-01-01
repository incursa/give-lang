// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Bcl;

static class PacketChecks
{
    private const int Max = 1 << 20;

    public static void Run()
    {
        Check(Packets.Contract == "Give.Segments.Packets.v1", "Packet contract changed");
        // Hand-encoded payloads of lengths 0, 3, 1, 0. Every prefix is a test case.
        byte[] wire = [0,0,0,0, 3,0,0,0, 0,255,91, 1,0,0,0, 7, 0,0,0,0];
        int pairs = 0;
        foreach (int size in Enumerable.Range(0, wire.Length + 1))
        foreach (int stop in new[] { 1, 2, 3, 4, 5 })
        foreach (int fragment in new[] { 1, 2, 8 })
        {
            Compare(wire, [0, 4, 11, 16, 20], size, 3, stop, fragment);
            pairs++;
        }
        byte[] large = new byte[Max + 4];
        large[2] = 16;
        large[^1] = 255;
        Compare(large, [0, large.Length], large.Length, Max, 2, 8191);
        Compare(large, [0, large.Length], large.Length - 1, Max, 2, 8191);
        InvalidInputs();
        Cancellation();
        Ownership();
        LargeOffset();
        Console.WriteLine($"PASS {pairs + 2} packet span/stream pairs, unsigned lengths, exact demand, " +
            "truncation offsets, cancellation, ownership and >4 GiB position.");
    }

    private static void Compare(byte[] wire, int[] ends, int size, int width, int stop, int fragment)
    {
        int complete = Array.FindLastIndex(ends, end => end <= size);
        int expected = Math.Min(complete, stop);
        int tail = ends[complete];
        foreach (bool stream in new[] { false, true })
        {
            int calls = 0, cursor = 0;
            using var input = new Forward(dest =>
            {
                Check(calls < stop && !dest.IsEmpty, "Unrequested read");
                int headerEnd = ends[calls] + 4;
                int fieldEnd = cursor < headerEnd ? headerEnd : ends[calls + 1];
                Check(dest.Length <= fieldEnd - cursor, "Read crossed a field boundary");
                int count = Math.Min(size - cursor, Math.Min(fragment, dest.Length));
                wire.AsSpan(cursor, count).CopyTo(dest);
                cursor += count;
                return count;
            });
            bool Visit(ReadOnlySpan<byte> payload, long index)
            {
                Check(index == calls && calls < expected, "Unexpected packet");
                int start = ends[calls] + 4, end = ends[calls + 1];
                ReadOnlySpan<byte> source = wire.AsSpan(start, end - start);
                Check(payload.SequenceEqual(source), "Wrong packet bytes");
                if (stream) Check(cursor == end, "Read ahead");
                else if (!source.IsEmpty)
                    Check(source.Overlaps(payload, out int offset) && offset == 0, "Copied payload");
                return ++calls < stop;
            }
            void Run()
            {
                if (stream) Packets.Visit(input, width, Visit);
                else Packets.Visit(wire.AsSpan(0, size), width, Visit);
            }
            if (complete < stop && tail != size)
            {
                var error = Throws<InvalidDataException>(Run);
                string field = size - tail < 4 ? $"header at byte offset {tail}." : $"payload at byte offset {tail + 4}.";
                Check(error.Message.Contains(field) && error.Message.Contains($"EOF at byte offset {size}."),
                    "Wrong truncation diagnostic");
            }
            else Run();
            Check(calls == expected && !input.Closed, "Wrong visits or ownership");
            if (stream) Check(cursor == (calls == stop ? ends[calls] : size), "Wrong stream position");
        }
    }

    private static void InvalidInputs()
    {
        using var untouched = new Forward(_ => throw new Exception("Unexpected read"));
        foreach (int width in new[] { int.MinValue, -1, 0, Max + 1, int.MaxValue })
        {
            Throws<ArgumentOutOfRangeException>(() => Packets.Visit(untouched, width, Unexpected));
            Throws<ArgumentOutOfRangeException>(() => Packets.Visit(""u8, width, Unexpected));
        }
        Throws<ArgumentNullException>(() => Packets.Visit((Stream)null!, 1, Unexpected));
        Throws<ArgumentNullException>(() => Packets.Visit(untouched, 1, null!));
        Throws<ArgumentNullException>(() => Packets.Visit(""u8, 1, null!));
        foreach (int count in new[] { -1, 5 })
        {
            using var broken = new Forward(_ => count);
            Throws<InvalidDataException>(() => Packets.Visit(broken, 1, Unexpected));
        }

        foreach (byte[] header in new byte[][] { [2,0,0,0], [0,0,0,1], [0,0,0,128], [255,255,255,255] })
        {
            byte[] wire = [0,0,0,0, ..header, 99];
            int cursor = 0;
            using var input = new Forward(dest =>
            {
                Check(cursor < 8 && dest.Length <= 8 - cursor, "Read oversized payload");
                dest[0] = wire[cursor++];
                return 1;
            });
            static bool First(ReadOnlySpan<byte> bytes, long index) => bytes.IsEmpty && index == 0;
            var span = Throws<InvalidDataException>(() => Packets.Visit(wire, 1, First));
            var stream = Throws<InvalidDataException>(() => Packets.Visit(input, 1, First));
            Check(cursor == 8 && span.Message == stream.Message && span.Message.Contains("maximum 1 at byte offset 4."),
                "Oversized header misclassified");
        }
    }

    private static void Cancellation()
    {
        using var untouched = new Forward(_ => throw new Exception("Unexpected read"));
        var cancelled = new CancellationToken(true);
        Throws<OperationCanceledException>(() => Packets.Visit(untouched, 1, Unexpected, cancelled));
        Throws<OperationCanceledException>(() => Packets.Visit(""u8, 1, Unexpected, cancelled));
        // Cancel on a header, a payload fragment, its final byte, or clean EOF.
        byte[] data = [2,0,0,0, 1,2];
        for (int at = 1; at <= data.Length + 1; at++)
        {
            int reads = 0, calls = 0;
            using var source = new CancellationTokenSource();
            using var input = new Forward(dest =>
            {
                if (++reads == at) source.Cancel();
                if (reads > data.Length) return 0;
                dest[0] = data[reads - 1];
                return 1;
            });
            var error = Throws<OperationCanceledException>(() =>
                Packets.Visit(input, 2, (_, _) => ++calls == 1, source.Token));
            Check(error.CancellationToken == source.Token && calls == (at == 7 ? 1 : 0) &&
                reads == at && !input.Closed, "Cancellation lost during read");
        }
        foreach (bool more in new[] { true, false })
        foreach (bool stream in new[] { true, false })
        {
            using var source = new CancellationTokenSource();
            using var input = new MemoryStream(data);
            bool Cancel(ReadOnlySpan<byte> _, long index) { source.Cancel(); return more; }
            var error = Throws<OperationCanceledException>(() =>
            {
                if (stream) Packets.Visit(input, 2, Cancel, source.Token);
                else Packets.Visit(data, 2, Cancel, source.Token);
            });
            Check(error.CancellationToken == source.Token, "Cancellation lost after visitor");
        }
    }

    private static void Ownership()
    {
        using var input = new MemoryStream([99, 0,0,0,0, 1,0,0,0, 7, 255]);
        input.Position = 1;
        Packets.Visit(input, 1, (_, _) => false);
        Check(input.Position == 5, "Did not stop on empty packet");
        var error = new IOException("Failure");
        Check(Throws<IOException>(() => Packets.Visit(input, 1, (_, _) => throw error)) == error &&
            input.ReadByte() == 255, "Read beyond visitor failure");
        using var broken = new Forward(_ => throw error);
        Check(Throws<IOException>(() => Packets.Visit(broken, 1, Unexpected)) == error &&
            !broken.Closed && broken.Reads == 1, "Retried or disposed after read failure");
    }

    private static void LargeOffset()
    {
        // 4096 complete 1 MiB payloads, 4096 four-byte headers, then one header byte.
        int visits = 0;
        bool sentTail = false;
        using var input = new Forward(dest =>
        {
            if (sentTail) return 0;
            if (visits == 4096)
            {
                sentTail = true;
                dest[0] = 1;
                return 1;
            }
            dest.Clear();
            if (dest.Length == 4) dest[2] = 16;
            return dest.Length;
        });
        var error = Throws<InvalidDataException>(() =>
            Packets.Visit(input, Max, (bytes, index) => index == visits++ && bytes.Length == Max));
        Check(visits == 4096 && error.Message.Contains("header at byte offset 4294983680.") &&
            error.Message.Contains("EOF at byte offset 4294983681."), "Wrong 64-bit packet offset");
    }

    private static bool Unexpected(ReadOnlySpan<byte> _, long index) =>
        throw new Exception($"Unexpected packet {index}");

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}
