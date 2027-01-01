using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bench;

namespace Access;

internal static class Program
{
    private const int Left = 123456789, Right = 987654321;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Kernel(int seed, int rounds)
    {
        uint x = (uint)seed;
        for (int i = 0; i < rounds; ++i)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return unchecked((int)x);
    }

    private static async Task<int> Direct(Func<int, CancellationToken, Task<int>> compute)
    {
        var results = await Task.WhenAll(compute(Left, default), compute(Right, default));
        return unchecked(results[0] + results[1]);
    }

    private static async Task Main(string[] args)
    {
        if (args is not ([_] or [_, "--check"])) throw new ArgumentException("Use run.sh [--check].");
        bool check = args.Length == 2;
        string dir = args[0];
        Checks.Require(!Directory.EnumerateFileSystemEntries(dir).Any(), "expected empty generated-data directory");
        await Checks.Run(dir).WaitAsync(TimeSpan.FromSeconds(20));
        string oracle = Files.Generate(dir);
        var a = new List<object>();
        var b = new List<object>();
        int repeats = check ? 1 : 5;

        foreach (var (rounds, expected) in new (int, uint)[] { (0, 1111111110), (1, 2963372350),
                     (256, 2463607591), (8_000_000, 2918781402) })
        foreach (var claim in new[] { Claim.Shared, Claim.Exclusive })
        {
            int batch = check || rounds >= 1_000_000 ? 1 : 128;
            for (int sample = check ? 0 : -1; sample < repeats; ++sample)
            foreach (bool generated in new[] { sample % 2 != 0, sample % 2 == 0 })
            {
                var owner = new AccessGate();
                var compute = new Operation<int>(owner, claim, Promise.Settles | Promise.Omissible,
                    (seed, ct) => Task.Run(() => Kernel(seed, rounds), ct)).Bind(owner, claim, Promise.Omissible);
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < batch; ++i)
                {
                    int result = generated ? await Rules.Pair(Left, Right, compute, default) : await Direct(compute);
                    Checks.Require(unchecked((uint)result) == expected, "wrong xorshift result");
                }
                double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / batch;
                Checks.Require(owner.Grants == 2 * batch, "missing kernel calls");
                if (sample >= 0) a.Add(new { sample, generated, rounds, claim = claim.ToString(), batch,
                    result = expected, nsPerPair = ns, owner.Grants, owner.Queued, owner.PeakReaders });
            }
        }

        foreach (var mode in Enum.GetValues<Admission>())
        for (int sample = check ? 0 : -1; sample < repeats; ++sample)
        foreach (bool generated in new[] { sample % 2 != 0, sample % 2 == 0 })
        {
            long start = Stopwatch.GetTimestamp();
            var scan = await Files.Scan(dir, mode, generated, oracle);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (sample >= 0) b.Add(new { sample, generated, mode = mode.ToString(), ms, scan });
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, source = "9b6188d", workload = "generated-access-v1", check,
            runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(), processors = Environment.ProcessorCount,
            concurrency = 2, repeats, seeds = new[] { Left, Right }, oracle,
            checks = new { writerBarrierReaders = 32, cancellationRaces = 64, independentHandles = 2,
                splitResult = 1, atomicResult = 64, sameSizeDecoys = 4, realPairs = 8 },
            sampling = new { exploratory = true, warmups = check ? 0 : 1, tieredCompilation = false,
                a = "matched xorshift pair including task scheduling",
                b = "synthetic warm file scan through ledger verification" }, a, b
        }, JsonSerializerOptions.Web));
    }
}
