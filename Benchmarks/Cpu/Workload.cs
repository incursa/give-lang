using System.Globalization;
using Preview;

internal sealed record Workload(string Variant, int Rounds, int Repeat, int Workers, bool Trace)
{
    internal const int Left = 123456789;
    internal const int Right = 987654321;
    internal const int DefaultRounds = 8_000_000;

    internal static Workload Parse(string[] args)
    {
        const string usage = "Cpu [--variant auto|serial|direct|parallel|fused|add] [--rounds 0..2147483647] " +
            "[--repeat 1..10000] [--workers 1..256] [--trace]";
        string variant = "auto";
        int rounds = DefaultRounds, repeat = 9, workers = 2;
        bool trace = false;
        HashSet<string> seen = [];
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!seen.Add(key)) throw new ArgumentException(usage);
            if (key == "--trace")
            {
                trace = true;
                continue;
            }
            if (++i == args.Length) throw new ArgumentException(usage);
            string value = args[i];
            int Number(int min, int max) =>
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
                    ? n : throw new ArgumentException(usage);
            switch (key)
            {
                case "--variant" when value is "auto" or "serial" or "direct" or "parallel" or "fused" or "add":
                    variant = value;
                    break;
                case "--rounds": rounds = Number(0, int.MaxValue); break;
                case "--repeat": repeat = Number(1, 10_000); break;
                case "--workers": workers = Number(1, 256); break;
                default: throw new ArgumentException(usage);
            }
        }
        return new(variant, rounds, repeat, workers, trace);
    }

    // All callback paths use this loop. The shift to the right is logical.
    internal static int Mix(int seed, int rounds)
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

    // Keep both independent dependency chains in one thread. The processor can
    // issue operations on one lane while the other awaits its previous result.
    private static int Fused(int rounds)
    {
        uint x = Left, y = Right;
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            y ^= y << 13;
            x ^= x >> 17;
            y ^= y >> 17;
            x ^= x << 5;
            y ^= y << 5;
        }
        return unchecked((int)(x + y));
    }

    // The probe wraps the kernel only outside the measured samples.
    internal uint Run(Func<int, int, int> mix) => unchecked((uint)(Variant switch
    {
        "auto" => Cpu.Pair(Left, Right, Rounds, mix),
        "serial" => Cpu.SerialPair(Left, Right, Rounds, mix),
        "parallel" when Workers > 1 => ForkJoin(mix),
        "parallel" or "direct" => mix(Left, Rounds) + mix(Right, Rounds),
        "fused" => Fused(Rounds),
        "add" => Cpu.Sum(Left, Right),
        _ => throw new InvalidOperationException(Variant)
    }));

    // Explicit scheduling is restricted to the hand-written parallel comparator.
    private int ForkJoin(Func<int, int, int> mix)
    {
        var right = Task.Run(() => mix(Right, Rounds));
        int left = mix(Left, Rounds);
        return unchecked(left + right.GetAwaiter().GetResult());
    }

    internal void Check(uint checksum)
    {
        uint expected = (Variant == "add" ? 0 : Rounds) switch
        {
            0 => 1_111_111_110u,
            1 => 2_963_372_350u,
            10 => 328_722_290u,
            DefaultRounds => 2_918_781_402u,
            _ => unchecked((uint)(Mix(Left, Rounds) + Mix(Right, Rounds)))
        };
        if (checksum != expected)
            throw new InvalidOperationException($"Unexpected checksum {checksum}, expected {expected}.");
    }
}
