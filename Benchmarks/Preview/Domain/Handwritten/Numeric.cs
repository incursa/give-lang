// Benchmark control only. Match the generated calling convention so that
// the same preloaded driver and production CSV framing can run either DLL.
namespace Give.Generated;

public static class Numeric
{
    private const long Max = 3155378975999999999L;
    public static int Run(long[] input, out long result)
    {
        result = 0;
        if (input is not { Length: 4 }) return 5;
        long start = input[0], end = input[1], otherStart = input[2], otherEnd = input[3];
        if (start < 0 || start > end || end > Max ||
            otherStart < 0 || otherStart > otherEnd || otherEnd > Max) return 4;
        long lower = System.Math.Max(start, otherStart);
        long upper = System.Math.Min(end, otherEnd);
        if (lower < upper) result = upper - lower;
        return 0;
    }
}
