// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using Monad.MapExecution;

internal readonly record struct Outcome(int Status, long Value = 0)
{
    public static readonly Outcome Overflow = new(1);
    public static readonly Outcome DivisionByZero = new(2);
    public static readonly Outcome Bounds = new(3);
    public static readonly Outcome Contract = new(4);
    public static readonly Outcome Invalid = new(5);
    public static Outcome Int(BigInteger n) =>
        n < int.MinValue || n > int.MaxValue ? Overflow : new(0, (int)n);
    public static Outcome Long(BigInteger n) =>
        n < long.MinValue || n > long.MaxValue ? Overflow : new(0, (long)n);

    // Decode the host exception separately from the compiler's failure classifier.
    public static Outcome Observe(Func<object> run, bool wide = false)
    {
        try { return new(0, wide ? (long)run() : (int)run()); }
        catch (OverflowException) { return Overflow; }
        catch (DivideByZeroException) { return DivisionByZero; }
        catch (ArgumentOutOfRangeException) { return Bounds; }
        catch (ContractException) { return Contract; }
        catch (InvalidDataException) { return Invalid; }
    }
}

internal sealed class Disagreement(string target, Example row, Outcome actual)
    : Exception($"{target} at [{row}] expected {row.Expected}, got {actual}")
{
    public Outcome Actual => actual;
}

internal sealed record Example(long[] Cells, Outcome Expected, Outcome? Mutated = null)
{
    public override string ToString() => string.Join(",", Cells);
    public void Check(string target, Outcome actual)
    {
        void Compare()
        {
            if (actual != Expected) throw new Disagreement(target, this, actual);
        }

        if (Mutated is not { } witness) { Compare(); return; }
        var mismatch = Verify.Throws<Disagreement>(Compare, $"surviving mutant {target} at [{this}]");
        Verify.That(mismatch.Actual == witness, $"{target} at [{this}] expected mutant {witness}, got {actual}");
    }
}

internal static class Oracle
{
    // Guard division before computing an unbounded quotient. Work on magnitudes
    // so neither the host's signed remainder nor its minimum/-1 trap is the oracle.
    private static Outcome Divide(long x, long y, bool remainder = false, bool wide = false)
    {
        if (y == 0) return Outcome.DivisionByZero;
        BigInteger q = BigInteger.Abs(x) / BigInteger.Abs(y);
        if ((x < 0) != (y < 0)) q = -q;
        var value = remainder ? x - q * y : q;
        return wide ? Outcome.Long(value) : Outcome.Int(value);
    }

    private static Outcome Sum(Outcome a, Outcome b) =>
        a.Status != 0 ? a : b.Status != 0 ? b : Outcome.Int(a.Value + b.Value);

    public static Outcome Arithmetic(int kind, int x, int y, int z)
    {
        BigInteger a = x, b = y;
        switch (kind)
        {
            case 0: return Outcome.Int(a + b);
            case 1: return Outcome.Int(a - b);
            case 2: return Outcome.Int(a * b);
            case 3: return Divide(x, y);
            case 4: return Divide(x, y, remainder: true);
            case 5:
                if (y is < 0 or >= 32) return Outcome.Bounds;
                if (y == 0) return Outcome.Int(x);
                return Outcome.Int((a < 0 ? a + (BigInteger.One << 32) : a) / (BigInteger.One << y));
            case 6: return x < 0 ? Outcome.Contract : Divide(x, y);
            case 7:
            case 12:
                if (y == 0) return Outcome.Int(kind == 7 ? -17 : x);
                var quotient = Divide(x, y);
                if (quotient.Status != 0) return quotient;
                if (kind == 7) return Outcome.Int(quotient.Value > 0 ? 11 : -17);
                return Outcome.Int(quotient.Value > 0 ? x : y);
            case 8: return Sum(Outcome.Int(a + b), Outcome.Int(z));
            case 9: return Sum(Outcome.Int(x), Outcome.Int(b + z));
            case 10: return Sum(Outcome.Int(a + 1), Divide(18, y));
            case 11: return Outcome.Int(a * b + z);
            default: return Outcome.Contract;
        }
    }

    public static IEnumerable<Example> ArithmeticCases()
    {
        int[] edges = [int.MinValue, int.MinValue + 1, -46341, -37, -2, -1, 0, 1, 2, 7, 31, 32,
            46340, 46341, int.MaxValue - 1, int.MaxValue];
        foreach (int kind in Enumerable.Range(0, 14))
        foreach (int x in edges)
        foreach (int y in edges)
        foreach (int z in kind is 8 or 9 or 11 ? new[] { int.MinValue, -1, 0, 1, int.MaxValue } : [19])
            yield return new([kind, x, y, z], Arithmetic(kind, x, y, z));
    }

    public static IEnumerable<Example> WideCases()
    {
        // Include the first integer lost by a host that round-trips through
        // a JavaScript Number, and both sides of the square overflow frontier.
        const long odd = (1L << 53) + 1;
        long[] edges = [long.MinValue, long.MinValue + 1, -odd, -3037000500, -7, -1, 0, 1,
            2, 3037000499, 3037000500, odd, long.MaxValue - 1, long.MaxValue];
        foreach (long x in edges)
        foreach (long y in edges)
        {
            yield return new([0, x, y], Outcome.Long((BigInteger)x + y));
            yield return new([1, x, y], Outcome.Long((BigInteger)x - y));
            yield return new([2, x, y], Outcome.Long((BigInteger)x * y));
            yield return new([3, x, y], Divide(x, y, wide: true));
            yield return new([4, x, y], Divide(x, y, remainder: true, wide: true));
        }
    }

    // The shop charges 80 cents per started dozen. This expression also
    // defines the overflow boundary without evaluating the Give operations.
    public static Outcome Price(int labels) => labels < 0 ? Outcome.Contract :
        Outcome.Int(((BigInteger)labels + 11) / 12 * 80);

    public static IEnumerable<Example> LoopCases()
    {
        // The first nonnegative year starts charging. Year three stops
        // the scan if encountered. All charges have the same sign, so the
        // last balance fits exactly when every intermediate balance fits.
        (int, int)[] windows = [(0, 0), (2, -1), (-4, 0), (-3, 1), (0, 3), (0, 4), (2, 6),
            (3, 9), (4, 7), (int.MinValue, int.MinValue + 2), (int.MaxValue - 3, int.MaxValue)];
        foreach (var (first, stop) in windows)
        foreach (int balance in new[] { int.MinValue, -2, 0, 19, int.MaxValue })
        foreach (int divisor in new[] { -5, -1, 0, 1, 7, 121 })
        {
            int end = first <= 3 ? Math.Min(stop, 3) : stop;
            long count = Math.Max(0, (long)end - Math.Max(0, first));
            var expected = count == 0 ? Outcome.Int(balance) : divisor == 0 ? Outcome.DivisionByZero :
                Outcome.Int(balance + count * (120 / divisor));
            yield return new([first, stop, balance, divisor], expected);
        }
    }
}
