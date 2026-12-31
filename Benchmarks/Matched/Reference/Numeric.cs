namespace Give.Generated;

public static class Numeric
{
    public static int Run(long[] input, out long value)
    {
        value = 0;
        if (input is not { Length: 4 }) return 5;
        long a = input[0], b = input[1], c = input[2], d = input[3];
#if CAPACITY
        if (a < 0 || b < 0 || c < 0 || d < 0) return 4;
        if (a > b && c == 0) return 2;
        long extra = a <= b ? 0 : (a - b - 1) / c + 1;
        if (d > long.MaxValue - extra) return 1;
        value = d + extra;
#elif ALPHA
        if (a is < 0 or > 255 || b is < 0 or > 255 || c is < 0 or > 255 || d is < 0 or > 255) return 4;
        long front = b * 255, back = d * (255 - b), total = front + back;
        value = total == 0 ? 0 : (a * front + c * back + total / 2) / total;
#elif ROUTE
        if (a is < 0 or > uint.MaxValue || b is < 0 or > uint.MaxValue ||
            c is < 0 or > 32 || d is < 0 or > uint.MaxValue) return 4;
        int shift = 32 - (int)c;
        value = (a >>> shift) == (b >>> shift) ? d : -1;
#elif ORIENT
        if (a is < int.MinValue or > int.MaxValue || b is < int.MinValue or > int.MaxValue ||
            c is < int.MinValue or > int.MaxValue || d is < int.MinValue or > int.MaxValue) return 4;
        value = a * d - b * c;
#elif CIVIL
        if (a is < 1 or > 9999 || b is < 1 or > 12 || c < 1 || d is < 0 or >= 1440) return 4;
        bool leap = a % 4 == 0 && (a % 100 != 0 || a % 400 == 0);
        long days = b == 2 ? (leap ? 29 : 28) : b is 4 or 6 or 9 or 11 ? 30 : 31;
        if (c > days) return 4;
        long y = a - 1;
        long ordinal = y * 365 + y / 4 - y / 100 + y / 400 + (367 * b - 362) / 12
            - (b <= 2 ? 0 : leap ? 1 : 2) + c - 1;
        value = ordinal * 1440 + d;
#else
#error Unknown workload
#endif
        return 0;
    }
}
