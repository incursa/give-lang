// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

/// <summary>Bounded waves over a borrowed synchronous stream. Only for pure reductions
/// over independent LF records. Return a private complete vector per block.
/// A block includes each terminator and may end without LF only at EOF.</summary>
public static class LineReduction
{
    // At most one signed int per input byte. Even all int.MinValue contributions
    // fit in a long at this inclusive limit, for any regrouping of complete records.
    public const long MaxBytes = 1L << 32;

    /// <summary>Read complete LF records until the visitor returns false.
    /// Read-ahead stays in the 16 KiB buffer. Never validate a dormant suffix.
    /// Bytes are borrowed until return. Offsets count consumed bytes.</summary>
    public static void Visit(Stream input, Func<ReadOnlySpan<byte>, long, bool> visitor,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(visitor);
        token.ThrowIfCancellationRequested();
        byte[] buffer = new byte[16384], line = new byte[1 << 20];
        int used = 0;
        long origin = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int n = input.Read(buffer, 0, buffer.Length);
            token.ThrowIfCancellationRequested();
            if (n == 0)
            {
                if (used != 0) visitor(line.AsSpan(0, used), origin);
                token.ThrowIfCancellationRequested();
                return;
            }
            var rest = buffer.AsSpan(0, n);
            while (!rest.IsEmpty)
            {
                int lf = rest.IndexOf((byte)10);
                int size = lf < 0 ? rest.Length : lf + 1;
                if (origin + used + size > MaxBytes)
                    throw new InvalidDataException("Line reduction exceeds 4 GiB.");
                if (used + size > line.Length)
                    throw new InvalidDataException($"Line at byte {origin} exceeds {line.Length} bytes.");
                rest[..size].CopyTo(line.AsSpan(used));
                used += size;
                rest = rest[size..];
                if (lf < 0) break;
                token.ThrowIfCancellationRequested();
                bool more = visitor(line.AsSpan(0, used), origin);
                token.ThrowIfCancellationRequested();
                if (!more) return;
                origin += used;
                used = 0;
            }
        }
    }

    public static long[] Run(Stream input, int bins, Func<byte[], CancellationToken, long[]> reduce,
        int workers = 1, int blockBytes = 1 << 20, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reduce);
        return RunAtOffsets(input, bins, (block, _, ct) => reduce(block, ct), workers, blockBytes, token);
    }

    /// <summary>Also pass each block's absolute offset from the start of this invocation.</summary>
    public static long[] RunAtOffsets(Stream input, int bins, Func<byte[], long, CancellationToken, long[]> reduce,
        int workers = 1, int blockBytes = 1 << 20, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(reduce);
        if (bins is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(bins));
        if (workers is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(workers));
        if (blockBytes is < 1 or > 1 << 20) throw new ArgumentOutOfRangeException(nameof(blockBytes));
        token.ThrowIfCancellationRequested();
        var total = new long[bins];
        byte[] scratch = new byte[blockBytes];
        int used = 0;
        long offset = 0;
        bool eof = false;
        var wave = new List<(byte[] Block, long Offset)>(workers);
        while (!eof)
        {
            wave.Clear();
            ExceptionDispatchInfo? readError = null;
            try
            {
                while (!eof && wave.Count < workers)
                {
                    while (used < scratch.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int n = input.Read(scratch, used, scratch.Length - used);
                        token.ThrowIfCancellationRequested();
                        if (n == 0) { eof = true; break; }
                        used += n;
                        if (offset + used > MaxBytes)
                            throw new InvalidDataException("Line reduction exceeds 4 GiB.");
                    }
                    if (used == 0) break;
                    int end = eof ? used : scratch.AsSpan(0, used).LastIndexOf((byte)'\n') + 1;
                    if (end == 0)
                    {
                        // Exactly full unterminated last line. Probe EOF without admitting
                        // a second block. On oversize the failing stream may have advanced.
                        token.ThrowIfCancellationRequested();
                        int next = input.ReadByte();
                        token.ThrowIfCancellationRequested();
                        if (next != -1)
                            throw new InvalidDataException($"Line at byte {offset} exceeds {blockBytes} bytes.");
                        eof = true;
                        end = used;
                    }
                    wave.Add((scratch[..end], offset));
                    offset += end;
                    used -= end;
                    scratch.AsSpan(end, used).CopyTo(scratch);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                readError = ExceptionDispatchInfo.Capture(error);
            }

            // Pure callback failures are ordered values within this wave. An earlier failed
            // block wins even if a later worker finished first, or read-ahead failed.
            var results = CollectionExecution.Map(wave, Evaluate, workers, token);
            foreach (var result in results)
            {
                result.Error?.Throw();
                for (int i = 0; i < bins; i++) total[i] = checked(total[i] + result.Values[i]);
            }
            readError?.Throw();
        }
        token.ThrowIfCancellationRequested();
        return total;

        (long[] Values, ExceptionDispatchInfo? Error) Evaluate((byte[] Block, long Offset) item)
        {
            try
            {
                var result = reduce(item.Block, item.Offset, token);
                if (result == null || result.Length != bins)
                    throw new InvalidDataException("Wrong reduction width.");
                return (result, null);
            }
            catch (Exception error) when (error is not OutOfMemoryException &&
                !(error is OperationCanceledException c && token.IsCancellationRequested && c.CancellationToken == token))
            {
                return ([], ExceptionDispatchInfo.Capture(error));
            }
        }
    }
}
