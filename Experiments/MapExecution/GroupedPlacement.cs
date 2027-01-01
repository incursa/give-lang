// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.MapExecution;

// One runner belongs to one bound component. Only timing and a coarse key
// distribution survive a call. Neither can authorize a row, read or write.
internal sealed class GroupedPlacement(TimeProvider clock)
{
    internal enum Choice { Cpu, Compare, Device }
    internal enum Pattern { Small, Single, Clustered, Few, Spread }
    internal readonly record struct Shape(int Rows, Pattern Pattern);

    private const int Warm = 8, Votes = 5, Review = 64;
    private readonly long[] cpu = new long[Votes], gpu = new long[Votes];
    private Shape? active;
    private int warm, votes, losses, untilReview;
    private bool device, disabled, retired;
    private double trials;
    internal bool Enabled => !disabled;
    internal void Check() { if (retired) throw new InvalidOperationException("Discard this batch runner after a device error."); }

    internal void Invalidate() => active = null;
    internal void Offline() => disabled = true;
    internal void Retire() => retired = true;

    internal Choice Select(Shape shape)
    {
        Check();
        if (disabled || shape.Pattern == Pattern.Small) { Invalidate(); return Choice.Cpu; }
        if (active != shape)
        {
            active = shape;
            warm = votes = losses = untilReview = 0;
            device = false;
            trials = 0;
        }
        if (warm < Warm) return Choice.Cpu;
        if (untilReview > 0) return device ? Choice.Device : Choice.Cpu;
        return Choice.Compare;
    }

    internal long Start() => clock.GetTimestamp();
    internal long Elapsed(long mark) => Math.Max(1, clock.GetTimestamp() - mark);

    internal void Record(Choice choice, long cpuTicks, long deviceTicks)
    {
        if (active == null || disabled) return;
        if (untilReview > 0) { untilReview--; return; }
        if (choice == Choice.Cpu)
        {
            // Ignore the first calls while the CPU path warms up. Avoid
            // opening a device for a very cheap series of small batches.
            cpu[warm++ % Votes] = cpuTicks;
            if (warm == Warm)
            {
                long median = Median(cpu);
                if (median * (double)Review < clock.TimestampFrequency / 100d)
                {
                    warm = 0;
                    untilReview = Review;
                }
            }
            return;
        }
        // Include first dispatch and validation in the cost, leaving
        // one-off setup time out of the steady state median.
        trials += deviceTicks;
        if (votes == 0) { votes++; return; }
        cpu[votes - 1] = cpuTicks;
        gpu[votes - 1] = deviceTicks;
        if (votes++ != Votes) return;
        int wins = 0;
        for (int i = 0; i < Votes; i++) if (gpu[i] < cpu[i]) wins++;
        long c = Median(cpu), g = Median(gpu);
        // A switch needs four agreeing pairs, a clear median lead and
        // savings over a review window that cover the cost of the tests.
        device = wins >= 4 && g < c * 0.875 && (c - g) * (double)Review > trials;
        losses = device ? 0 : Math.Min(3, losses + 1);
        untilReview = Review << Math.Max(0, losses - 1);
        trials = 0;
        votes = 0;
    }

    private static long Median(long[] samples)
    {
        Span<long> copy = stackalloc long[Votes];
        samples.CopyTo(copy);
        copy.Sort();
        return copy[Votes / 2];
    }
}
