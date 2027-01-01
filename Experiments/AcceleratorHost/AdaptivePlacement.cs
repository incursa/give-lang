// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Library;

namespace Monad.AcceleratorHost;

// One runner, device and verified model. Keep only size and timings, never
// inputs, outputs, authority or a fact that could make a region eligible.
internal sealed class AdaptivePlacement(ByteGraph graph)
{
    private const int Sizes = 4, Warm = 4, Pairs = 5, Review = 64;
    private readonly List<Window>[] history = graph.Nodes.Select(_ => new List<Window>(Sizes)).ToArray();

    internal Decision Select(int slot, int bytes, int remaining)
    {
        var recent = history[slot - graph.InputCount];
        var window = recent.Find(w => w.Bytes == bytes);
        if (window != null) recent.Remove(window);
        else
        {
            if (recent.Count == Sizes) recent.RemoveAt(0);
            window = new(bytes);
        }
        recent.Add(window);
        return window.Select(remaining);
    }

    internal void Record(Visit[] visits, int remaining)
    {
        foreach (var visit in visits)
        {
            int index = visit.Slot - graph.InputCount;
            if (visit.Bytes == 0 || graph.Nodes[index].Transform == null) continue;
            history[index][^1].Record(visit, remaining);
        }
    }

    private sealed class Window(int bytes)
    {
        internal int Bytes => bytes;
        private readonly long[] cpu = new long[Pairs], device = new long[Pairs];
        private int warm, trials, defer, losses;
        private decimal expense;
        private Decision settled;

        internal Decision Select(int remaining)
        {
            if (defer > 0) return settled with { ReviewIn = defer };
            if (warm < Warm) return new(Route.Cpu, "CPU baseline");
            if (remaining <= Pairs - trials) return new(Route.Cpu, "short series");
            return new(Route.Compare, "verify costs");
        }

        internal void Record(Visit visit, int remaining)
        {
            if (defer > 0) { defer--; return; }
            long baseline = Math.Max(1, visit.Cpu.Ticks);
            if (warm < Warm)
            {
                // Skip the first CPU call. Even a free device would save
                // little on a series this cheap. Revisit after a full window.
                if (warm > 0) cpu[warm - 1] = baseline;
                if (++warm < Warm) return;
                long median = Median(cpu.AsSpan(0, Warm - 1));
                if ((decimal)median * Review < TimeSpan.TicksPerMillisecond * 10)
                {
                    settled = new(Route.Cpu, "low CPU cost", new(median, null, null, Review, null, null));
                    warm = 0;
                    defer = Review;
                }
                return;
            }
            if (visit.Route != Route.Compare) return;
            // End-to-end host time includes allocation, launch, input
            // transfer, synchronization and readback. The first comparison
            // also pays for startup, but is not a steady-state sample.
            long total = Math.Max(1, visit.Device.Ticks);
            expense += total;
            if (trials > 0)
            {
                cpu[trials - 1] = baseline;
                device[trials - 1] = total;
            }
            if (++trials <= Pairs) return;

            int wins = 0;
            for (int i = 0; i < Pairs; i++) if (device[i] < cpu[i]) wins++;
            long c = Median(cpu), g = Median(device);
            int uses = Math.Min(remaining, Review);
            decimal savings = ((decimal)c - g) * uses;
            var cost = new CostReview(c, g, wins, uses, expense, savings);
            settled = wins < 4 ? new(Route.Cpu, "too few device wins", cost) :
                10m * g >= 9m * c ? new(Route.Cpu, "insufficient device margin", cost) :
                savings <= expense ? new(Route.Cpu, "unrecovered probe cost", cost) :
                new(Route.Device, "measured device lead", cost);
            losses = settled.Route == Route.Device ? 0 : Math.Min(3, losses + 1);
            defer = Review << Math.Max(0, losses - 1);
            trials = 0;
            expense = 0;
        }

        private static long Median(ReadOnlySpan<long> values)
        {
            Span<long> sorted = stackalloc long[values.Length];
            values.CopyTo(sorted);
            sorted.Sort();
            return sorted[sorted.Length / 2];
        }
    }
}
