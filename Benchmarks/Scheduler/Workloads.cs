using System.Runtime.CompilerServices;
using Monad.Computation;

namespace Monad.Scheduler;

internal static class Workloads
{
    internal const uint Left = 123456789, Right = 987654321;
    internal const int Long = 8_000_000, Grain = 50_000;
    internal static readonly long[] Seeds = [Left, Right];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static uint Mix(uint x, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return x;
    }

    internal static Activity Apply(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "uint32", [.. inputs], [], []);
    private static Activity Argument(int id) =>
        new(id, Form.Argument, "seed", "uint32", [], [], [], Literal: id - 1);

    internal static readonly Plan Pair = Plan.Create([
        Argument(1), Argument(2), Apply(3, "mix", 1), Apply(4, "mix", 2), Apply(5, "add", 3, 4)
    ], 5);

    // Two independent branches, a fork inside one branch, two joins, a
    // status-only dependency and one node deliberately outside the closure.
    internal static readonly Plan Skew = Plan.Create([
        Argument(1), Argument(2), Apply(3, "long", 1), Apply(4, "short", 2),
        Apply(5, "medium", 4), Apply(6, "small", 4), Apply(7, "add", 5, 6),
        Apply(8, "tail", 7) with { After = [3] }, Apply(9, "add", 3, 8),
        Apply(10, "unused", 1)
    ], 9);

    internal static long Cost(Activity a) => a.Name switch
    {
        "long" => Long, "short" => 500_000, "medium" => 3_000_000,
        "small" => 1_000_000, "tail" => 250_000, _ => 0
    };

    internal static long SkewKernel(Activity a, ReadOnlySpan<long> inputs, CancellationToken _) =>
        a.Name switch
        {
            "add" => unchecked((uint)(inputs[0] + inputs[1])),
            "unused" => throw new InvalidOperationException("Executed a dead branch."),
            _ => Mix((uint)inputs[0], checked((int)Cost(a)))
        };

    internal static uint DirectSkew()
    {
        uint left = Mix(Left, Long), right = Mix(Right, 500_000);
        uint sum = unchecked(Mix(right, 3_000_000) + Mix(right, 1_000_000));
        return unchecked(left + Mix(sum, 250_000));
    }

    internal static uint Direct(int rounds) => unchecked(Mix(Left, rounds) + Mix(Right, rounds));

    internal static uint Pool(int rounds)
    {
        var right = Task.Run(() => Mix(Right, rounds));
        uint left = Mix(Left, rounds);
        return unchecked(left + right.GetAwaiter().GetResult());
    }

    internal static Kernel PairKernel(int rounds) => (a, inputs, _) => a.Name == "mix"
        ? Mix((uint)inputs[0], rounds)
        : unchecked((uint)(inputs[0] + inputs[1]));
}
