using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Acme;
using Bench;
#if ADAPTIVE
using Monad.Runtime;
#endif

// The consumer has file references only. The same assembly entry points are
// statically reachable from the JIT and Native AOT builds.
internal static class Program
{
    private const int Left = 123456789, Right = 987654321;
    private static readonly Func<int, int, int> Kernel = Spin;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        switch (args)
        {
            case ["check"]:
                Check();
                break;
            case ["ship", var path]:
                Ship(path);
                break;
#if ADAPTIVE
            case ["probe", var size, var budget]:
                Probe(Number(size, 0, 8_000_000), Number(budget, 1, 2));
                break;
#endif
            case ["pair", "direct" or "export", var rounds, var reps, var workers]:
                Pair(args[1] == "direct", Number(rounds, 0, 8_000_000), Number(reps, 1, 1_000_000),
                    Number(workers, 1, 2));
                break;
            default:
                Console.Error.WriteLine("check | ship FILE | pair direct|export ROUNDS REPS WORKERS");
                return 1;
        }
        return 0;
    }

#if ADAPTIVE
    // Separate process: tracing must not alter either timed execution or profiling.
    private static void Probe(int rounds, int workers)
    {
        using var policy = CpuExecution.Limit(workers);
        uint warm = Run(false, rounds, 4);
        using var trace = CpuExecution.Trace();
        uint result = Run(false, rounds, 1);
        Require(warm == unchecked(4 * result));
        var events = trace.Snapshot();
        var starts = events.Where(e => e.Phase == "start").ToArray();
        var ends = events.Where(e => e.Phase == "end").ToArray();
        Require(starts.Length == 2 && ends.Length == 2 && starts[0].Slot != starts[1].Slot);
        foreach (var start in starts)
            Require(ends.Any(end => end.Slot == start.Slot && end.Nanoseconds >= start.Nanoseconds));
        var overlap = Math.Max(0, ends.Min(e => e.Nanoseconds) - starts.Max(e => e.Nanoseconds));
        int threads = starts.Select(e => e.Thread).Distinct().Count();
        Console.WriteLine($$"""
            {"rounds":{{rounds}},"pair":{{result}},"workers":{{workers}},"reason":"{{starts[0].Reason}}",
             "threads":{{threads}},"overlap_ns":{{overlap}}}
            """);
    }
#endif

    private static int Number(string value, int min, int max) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
            ? n : throw new ArgumentException("Argument outside benchmark limits.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Spin(int seed, int rounds)
    {
        uint x = unchecked((uint)seed);
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return unchecked((int)x);
    }

    private static uint Run(bool direct, int rounds, int reps)
    {
        uint sum = 0;
        for (int i = 0; i < reps; i++)
        {
            int result = direct
                ? unchecked(Spin(Left, rounds) + Spin(Right, rounds))
                : Kernels.Pair(Left, Right, rounds, Kernel);
            sum = unchecked(sum + (uint)result);
        }
        return sum;
    }

    private static void Pair(bool direct, int rounds, int reps, int workers)
    {
#if ADAPTIVE
        using var policy = CpuExecution.Limit(workers);
#else
        Require(workers == 1);
#endif
        Require(!direct || workers == 1);
        // Per-process warmup includes at least three calls even for the long case.
        uint pair = Run(direct, rounds, 1);
        int warm = Math.Max(2, Math.Min(reps, 4096));
        Require(Run(direct, rounds, warm) == unchecked(pair * (uint)warm));
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        uint checksum = Run(direct, rounds, reps);
        long elapsed = Stopwatch.GetElapsedTime(start).Ticks * 100;
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        Require(checksum == unchecked(pair * (uint)reps));
        Console.WriteLine($$"""
            {"rounds":{{rounds}},"pair":{{pair}},"reps":{{reps}},"workers":{{workers}},"checksum":{{checksum}},
             "metrics":{"elapsed_ns":{{elapsed}},"allocated_bytes":{{allocated}}} }
            """);
    }

    private static void Ship(string path)
    {
#if ADAPTIVE
        using var policy = CpuExecution.Limit(1);
#endif
        // Synthetic TSV fixture. Include reading, parsing, validation and producing
        // the complete receipt stream. Hash it to make every output observable.
        int orders = 0, retail = 0, reused = 0;
        var receipts = new StringBuilder();
        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            var fields = line.Split('\t');
            Require(fields.Length == 5);
            int units = Number(fields[0], 1, 1000);
            int reuse = Number(fields[2], 0, 1);
            int price = Shipping.Price(units, fields[1]);
            int cartons = Shipping.Cartons(units, 6);
            var bytes = Shipping.Manifest(reuse, Encoding.UTF8.GetBytes(fields[3]), fields[4].Split('|'));
            var route = Shipping.ReadManifest(bytes);
            receipts.Append(price).Append('\t').Append(cartons).Append('\t').Append(route).Append('\n');
            orders++;
            if (units < 10) retail++;
            reused += reuse;
        }
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(receipts.ToString())));
        Console.WriteLine($$"""{"orders":{{orders}},"retail":{{retail}},"reused":{{reused}},"sha256":"{{digest}}"}""");
    }

    private static void Check()
    {
        int calls = 0;
        int Count(int seed, int rounds)
        {
            Interlocked.Increment(ref calls);
            return Spin(seed, rounds);
        }
        Require(Kernels.Choose(0, Left, 1, Count) == Left && calls == 0);
        Require(Kernels.Shared(Left, 2, Count) == unchecked(2 * Spin(Left, 2)) && calls == 1);
        Require(Kernels.Pair(Left, Right, 1, Count) == unchecked((int)2963372350u) && calls == 3);
        Require(Kernels.Pair(int.MinValue, -1, 0, Kernel) == int.MaxValue);
        Require(Shipping.Price(4, "pending") == 48 && Shipping.Price(10, "13") == 140);
        try { _ = Shipping.Price(10, "pending"); throw new Exception("Missing rate was accepted."); }
        catch (InvalidDataException) { }
        try { _ = Shipping.Cartons(1, 0); throw new Exception("Zero divisor was accepted."); }
        catch (InvalidDataException) { }
        var route = Shipping.Manifest(0, [], [" München ", "", "東京", "München"]);
        Require(Shipping.ReadManifest(route) == "München\n東京");
        var saved = Shipping.Manifest(1, route, []);
        Require(!ReferenceEquals(route, saved) && route.SequenceEqual(saved));
        var dynamicCode = RuntimeFeature.IsDynamicCodeSupported ? "true" : "false";
        Console.WriteLine($$"""
            {"ok":true,"runtime":"{{Environment.Version}}","dynamicCode":{{dynamicCode}},
             "skippedCalls":0,"sharedCalls":1,"pairCalls":2}
            """);
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Native benchmark validation failed.");
    }
}
