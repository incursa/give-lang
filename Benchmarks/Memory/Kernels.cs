using System.Runtime.CompilerServices;
using Monad.Runtime;

namespace MemoryBench;

internal sealed record Trial(string Track, string Group, string Variant, int Iterations, int Expected,
    Func<int> Run, int Calls = 0, int Skips = 0, int SnapshotBytes = 0, int HostCopyBytes = 0);

internal static class Kernels
{
    private const int A = 123456789, B = 987654321;

    // Keep the representation boundary visible to the optimizing JIT.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Typed(int a, int b) => unchecked(a + b);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Boxed(object a, object b) => unchecked((int)a + (int)b);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Slots(object[] slots) => unchecked((int)slots[0] + (int)slots[1]);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> Complete(int x) => Task.FromResult(x);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ValueTask<int> Inline(int x) => new(x);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Func<int, int> Capture(int rounds) => x => Work(x, rounds);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Work(int x, int rounds)
    {
        uint state = unchecked((uint)x);
        for (int i = 0; i < rounds; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
        }
        return unchecked((int)state);
    }

    // Matched provider calls with typed locals, only for completed successes.
    // No general-purpose joins, cancellation, trace or async failure handling.
    private static int CompletedPair(Func<int, CancellationToken, Task<int>> fetch)
    {
        var left = fetch(A, default);
        var right = fetch(B, default);
        return unchecked(left.GetAwaiter().GetResult() + right.GetAwaiter().GetResult());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Scan(int[] data, int stride)
    {
        // Every odd stride permutes the entire power-of-two-sized input.
        int sum = 0;
        for (int i = 0; i < data.Length; i++)
            sum = unchecked(sum + data[i * stride & (data.Length - 1)]);
        return sum;
    }

    public static byte[] Bytes(int count)
    {
        var result = new byte[count];
        int state = A;
        for (int i = 0; i < count; i++) result[i] = (byte)(state = Work(state, 1));
        return result;
    }

    public static IEnumerable<Trial> Cases(byte[] source, byte[] expected)
    {
        const int n = 32768, sum = A + B;
        yield return new("A", "slots", "typed", n, sum, () => Typed(A, B));
        yield return new("A", "slots", "boxed", n, sum, () => Boxed(A, B));
        yield return new("A", "slots", "object-array", n, sum, () => Slots([A, B]));
        yield return new("A", "slots", "cil-typed", n, sum, () => Rules.Sum(A, B));
        yield return new("A", "result", "task", n, sum, () => Complete(Typed(A, B)).GetAwaiter().GetResult());
        yield return new("A", "result", "value-task", n, sum, () => Inline(Typed(A, B)).GetAwaiter().GetResult());

        // Independent uint32 fixtures, calculated outside this implementation.
        foreach (var (rounds, answer) in new[] { (0, 1111111110u), (1, 2963372350u),
            (32, 2508871262u), (8000000, 2918781402u) })
        {
            string group = $"pair-{rounds}";
            int expectedSum = unchecked((int)answer);
            int count = rounds > 32 ? 1 : 4096;
            var cached = Capture(rounds);
            Func<int, CancellationToken, Task<int>> completed = (x, _) => Complete(Work(x, rounds));
            yield return new("A", group, "direct", count, expectedSum, () => unchecked(Work(A, rounds) + Work(B, rounds)));
            yield return new("A", group, "cil-cached", count, expectedSum, () => Rules.Pair(A, B, cached), 2);
            yield return new("A", group, "cil-capture", count, expectedSum, () => Rules.Pair(A, B, Capture(rounds)), 2);
            yield return new("A", group, "host-completed", count, expectedSum, () => CompletedPair(completed), 2);
            yield return new("A", group, "cil-read", count, expectedSum,
                () => Rules.PairRead(A, B, completed, default).GetAwaiter().GetResult(), 2);
        }
        Func<int, CancellationToken, Task<int>> identity = static (x, _) => Complete(x);
        yield return new("A", "demand", "cil-shared", 4096, A + A,
            () => Rules.Shared(A, 1, identity, default).GetAwaiter().GetResult(), 1);
        yield return new("A", "demand", "cil-skipped", 4096, A,
            () => Rules.Shared(A, 0, identity, default).GetAwaiter().GetResult(), 0, 1);

        foreach (int size in new[] { 4096, Manifest.Block, Library.MaxUnits })
        {
            var data = source[..size];
            int count = Math.Max(1, 1048576 / size);
            yield return new("A", $"echo-{size}", "cil-identity", count, data[^1],
                () => Rules.Echo(data, static x => x)[^1], 1, SnapshotBytes: 4 * size);
            yield return new("A", $"echo-{size}", "host-private-copy", count, data[^1],
                () => Library.Validate(data)[^1], SnapshotBytes: size);
        }

        int[] scan = Enumerable.Range(0, 1 << 20).ToArray();
        int total = unchecked((int)((long)scan.Length * (scan.Length - 1) / 2));
        foreach (int stride in new[] { 1, 1025 })
            yield return new("A", "locality", $"stride-{stride}", 1, total, () => Scan(scan, stride));

        // Each host reads the corpus once. CIL entry clones the 1-byte marker
        // on every call, then clones the returned marker or two 32-byte digests.
        const int digestCopies = Manifest.Chunks + Manifest.Chunks - Manifest.Included + 64 * Manifest.Included;
        foreach (var strategy in Enum.GetValues<Manifest.Strategy>())
        {
            bool direct = strategy == Manifest.Strategy.Direct;
            int copies = direct ? 0 : digestCopies + (strategy == Manifest.Strategy.Indexed ? 0 :
                Manifest.Length + Manifest.IncludedBytes);
            yield return new("B", "manifest", strategy.ToString(), 1, expected[0], () =>
            {
                var result = Manifest.Build(source, strategy);
                if (!result.AsSpan().SequenceEqual(expected)) throw new InvalidDataException("Manifest digest mismatch.");
                return result[0];
            }, direct ? 0 : Manifest.Included, direct ? 0 : Manifest.Chunks - Manifest.Included,
                copies, Manifest.Length + (strategy == Manifest.Strategy.Streaming ? Manifest.Length % Manifest.Block : 0));
        }
    }
}
