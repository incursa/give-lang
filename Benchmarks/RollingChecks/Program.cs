using System.Text.Json;
using Monad.Runtime;

namespace RollingChecks;

internal static partial class Program
{
    private static readonly BufferOperation Copy = new(0, 1, 1, (bytes, target) =>
    {
        bytes.CopyTo(target);
        return bytes.Length;
    });

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Preflight()
    {
        int pulls = 0;
        IEnumerable<byte[]> Source()
        {
            pulls++;
            yield return [1];
        }

        var options = new StreamOptions(2, 4, 32, 8, 39, 0) { Rolling = true };
        try
        {
            OrderedStream.Run(Source(), options, Copy, _ => 1, Copy, (_, _) => 0, false);
            throw new InvalidOperationException("Accepted less than one maximum reservation.");
        }
        catch (InvalidDataException) { }
        var stopped = new CancellationToken(true);
        try
        {
            OrderedStream.Run(Source(), options with { ByteLimit = 40 }, Copy,
                _ => 1, Copy, (_, _) => 0, false, stopped);
            throw new InvalidOperationException("Pre-canceled run succeeded.");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stopped) { }
        Check(pulls == 0, "Preflight or cancellation advanced the source.");
    }

    private static object Limits(int workers, int budget, int rawLimit, long byteLimit)
    {
        using var policy = CpuExecution.Limit(budget);
        int coordinator = Environment.CurrentManagedThreadId;
        int[] sizes = [7, 8, 1, 3, 4, 8, 2, 6, 7, 1, 1, 8, 2];
        int taken = 0, decided = 0, committed = 0, receipts = 0, raw = 0;
        int maxItems = 0, maxRaw = 0, maxCharge = 0;
        var transforms = new int[sizes.Length];

        // Each 1..8 byte input requires two 16-byte pool charges. Even a
        // permanently skipped transform contributes to the reservation.
        int Charge() => raw + 32 * (taken - receipts);
        void Coordinator() => Check(Environment.CurrentManagedThreadId == coordinator, "Ordered callback migrated.");

        IEnumerable<byte[]> Input()
        {
            for (byte i = 0; i < sizes.Length; i++)
            {
                Coordinator();
                Check(taken - receipts < 4 && raw < rawLimit && Charge() + 40 <= byteLimit,
                    $"Item {i} pulled without worst-case credit.");
                taken++;
                raw += sizes[i];
                maxItems = Math.Max(maxItems, taken - receipts);
                maxRaw = Math.Max(maxRaw, raw);
                maxCharge = Math.Max(maxCharge, Charge());
                yield return Enumerable.Repeat(i, sizes[i]).ToArray();
            }
        }

        int Decide(ReadOnlySpan<byte> projection)
        {
            Coordinator();
            Check(projection[0] == decided++, "Decision order changed.");
            return projection[0] % 2 == 0 ? -1 : 0;
        }

        var transform = Copy with { Invoke = (source, target) =>
        {
            Interlocked.Increment(ref transforms[source[0]]);
            target.Fill((byte)(source[0] + 100));
            return source.Length;
        }};
        int Commit(int tag, ReadOnlySpan<byte> bytes)
        {
            Coordinator();
            int i = committed++;
            Check(tag == 1 - i % 2 && bytes.Length == sizes[i] &&
                bytes.IndexOfAnyExcept((byte)(i + 100 * tag)) < 0, $"Wrong payload at {i}.");
            return 1000 + i;
        }
        var options = new StreamOptions(workers, 4, rawLimit, 8, byteLimit, 0)
        {
            Rolling = true,
            Observe = (n, tag, digest) =>
            {
                Coordinator();
                int i = receipts++;
                Check(committed == receipts && n == sizes[i] && digest[0] == i && tag == 1 - i % 2,
                    "Receipt order or retained projection changed.");
                raw -= n;
            }
        };
        var r = OrderedStream.Run(Input(), options, Copy, Decide, transform, Commit, false);
        Check(receipts == sizes.Length && decided == receipts && raw == 0 &&
            r is { Windows: 4, Count: 13, Transformed: 7, LastReceipt: 1012 }, "Wrong rolling totals.");
        Check(r.PeakItems == maxItems && r.PeakRawBytes == maxRaw && r.PeakReservedBytes == maxCharge &&
            r.PeakWorkers <= Math.Min(workers, budget), "Peak accounting disagrees with admission.");
        Check(!transforms.Where((calls, i) => calls != 1 - i % 2).Any(), "Wrong transform demand.");
        if (budget == 1 || workers == 1) Check(r.Queued == 0, "Helper bypassed the shared limit.");
        return new { workers, budget, rawLimit, byteLimit, r.PeakItems, r.PeakRawBytes, r.PeakReservedBytes,
            r.Windows, r.Count, r.Transformed, r.Queued, r.PeakWorkers };
    }
}
