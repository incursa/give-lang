// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace LineChecks;

internal static partial class Program
{
    // Generate the byte cap in memory with one LF per record. The reducer
    // models one int.MinValue per byte, the most negative allowed contribution.
    private sealed class Newlines(long remaining) : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, remaining);
            buffer.AsSpan(offset, n).Fill(10);
            remaining -= n;
            return n;
        }
    }

    private static void LargeInput()
    {
        const long max = 1L << 32;
        int blocks = 0;
        long[] WorstCase(byte[] bytes, long offset, CancellationToken token)
        {
            Check(offset == ((long)blocks << 20), "Block origin truncated");
            blocks++;
            return [(long)bytes.Length * int.MinValue];
        }

        using var complete = new Newlines(max);
        var total = LineReduction.RunAtOffsets(complete, 1, WorstCase);
        Check(total is [long.MinValue] && blocks == 4096, "Maximum signed reduction failed");
        blocks = 0;
        using var oversized = new Newlines(max + 1);
        Throws<InvalidDataException>(() => LineReduction.RunAtOffsets(oversized, 1, WorstCase));
        Check(blocks == 4096, "Admitted excess data");
    }

    // A forward-only stream. Both Read and the inherited ReadByte go through
    // the fragment limit and the optional hook, including the EOF probe.
    private sealed class Fragments(byte[] data, int fragment, Action<int, int>? afterRead = null) : Stream
    {
        public int Consumed { get; private set; }
        public int Reads { get; private set; }
        public bool Closed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            Reads++;
            int n = Math.Min(Math.Min(count, fragment), data.Length - Consumed);
            data.AsSpan(Consumed, n).CopyTo(buffer.AsSpan(offset, count));
            Consumed += n;
            afterRead?.Invoke(Consumed, n);
            return n;
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override bool CanRead => !Closed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long n, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long n) => throw new NotSupportedException();
        public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
    }

    // Independent byte-at-a-time specification. A terminator consumes one
    // byte of line credit. CR, NUL and bytes above 127 are ordinary payload.
    private static (bool Fits, long[] Totals) Oracle(byte[] bytes, int limit)
    {
        int line = 0;
        long lf = 0, cr = 0, sum = 0;
        foreach (byte b in bytes)
        {
            if (++line > limit) return (false, []);
            if (b == 10) { lf++; line = 0; }
            if (b == 13) cr++;
            sum += b;
        }
        return (true, [bytes.Length, lf, cr, sum]);
    }

    private static int[] Verify(byte[] bytes, int limit, int fragment)
    {
        var (fits, expected) = Oracle(bytes, limit);
        using var source = new Fragments(bytes, fragment);
        int offset = 0;
        var lengths = new List<int>();
        long[] Reduce(byte[] block, CancellationToken token)
        {
            Check(block.Length > 0 && block.Length <= limit, "Empty or padded callback block");
            Check(bytes.AsSpan(offset, block.Length).SequenceEqual(block), "Changed, lost or reordered input bytes");
            offset += block.Length;
            Check(block[^1] == 10 || offset == bytes.Length, "Split a logical line");
            lengths.Add(block.Length);
            return [block.Length, block.AsSpan().Count((byte)10), block.AsSpan().Count((byte)13),
                block.Sum(x => (long)x)];
        }

        if (fits)
        {
            var result = LineReduction.Run(source, 4, Reduce, blockBytes: limit);
            Check(result.SequenceEqual(expected) && source.Consumed == bytes.Length && offset == bytes.Length,
                "Wrong reduction or incomplete input");
        }
        else Throws<InvalidDataException>(() => LineReduction.Run(source, 4, Reduce, blockBytes: limit));
        Check(!source.Closed, "Reducer disposed the borrowed source");
        return [.. lengths];
    }

    private static int Framing()
    {
        int cases = 0;
        for (int length = 0; length <= 7; ++length)
        for (int mask = 0; mask < (1 << length); ++mask)
        {
            var data = new byte[length];
            for (int i = 0; i < length; i++)
                data[i] = (mask & (1 << i)) != 0 ? (byte)10 : (byte)((i % 3) switch { 0 => 13, 1 => 0, _ => 255 });
            for (int limit = 1; limit <= 5; ++limit)
            {
                var ordinary = Verify(data, limit, int.MaxValue);
                foreach (int fragment in new[] { 1, 3 })
                    Check(Verify(data, limit, fragment).SequenceEqual(ordinary), "Read fragmentation changed the blocks");
                cases += 3;
            }
        }

        const int max = 1 << 20;
        byte[] full = new byte[max];
        Verify(full, max, 8191);
        full[^1] = 10;
        Verify(full, max, 8191);
        Verify(new byte[max + 1], max, 8191);
        Verify("α\r\n\nβ\nγ"u8.ToArray(), 4, 1);
        return cases + 4;
    }
}
