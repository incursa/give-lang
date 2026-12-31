namespace SchedulerChecks;

internal static class XorShift
{
    internal static uint Run(uint x, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return x;
    }

    private static readonly uint[][] Powers = Build();

    // Compose the linear transform on the 32 basis vectors over GF(2).
    // The oracle never loops over the requested work.
    internal static uint Expected(uint seed, int rounds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rounds);
        for (int i = 0; rounds != 0; rounds >>= 1, i++)
            if ((rounds & 1) != 0) seed = Apply(Powers[i], seed);
        return seed;
    }

    private static uint[][] Build()
    {
        var powers = new uint[31][];
        powers[0] = new uint[32];
        for (int bit = 0; bit < 32; bit++)
        {
            uint x = 1u << bit;
            uint a = x ^ (x << 13);
            uint b = a ^ (a >> 17);
            powers[0][bit] = b ^ (b << 5);
        }
        for (int i = 1; i < powers.Length; i++)
        {
            var prior = powers[i - 1];
            powers[i] = prior.Select(x => Apply(prior, x)).ToArray();
        }
        return powers;
    }

    private static uint Apply(uint[] matrix, uint bits)
    {
        uint result = 0;
        for (int bit = 0; bits != 0; bit++, bits >>= 1)
            if ((bits & 1) != 0) result ^= matrix[bit];
        return result;
    }
}
