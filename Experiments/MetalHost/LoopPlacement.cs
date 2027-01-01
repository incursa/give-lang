// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Monad.Computation;
using Monad.Library;

internal static partial class LoopCommand
{
    // A placement decision belongs to this process and this compiled entry.
    // File lengths are scheduling hints only. A changed file takes the CPU path.
    private static int Automatic(EntryPackage package, bool transform, string[] paths, GroupedRows? groups = null)
    {
        const int maxShapes = 4;
        var baseline = CompileCpu(package, transform);
        var cpu = baseline.Run;
        using var sink = Output();
        if (paths.Length == 1)
        {
            Console.Error.WriteLine("Using CPU. Single request, no device setup.");
            Write(sink, cpu([Read(paths[0])]), transform);
            return 0;
        }

        var lengths = paths.Select(path => new FileInfo(path).Length).ToArray();
        var remaining = lengths.CountBy(n => n).ToDictionary();
        var shapes = new Dictionary<int, Placement>();
        var metal = new Lazy<MetalLoops>(() => MetalLoops.Emit(package));
        ILoopDevice Prepare(int length) => groups == null
            ? new Session(metal.Value, length) : new GroupSession(groups, length);
        var bridge = Path.Combine(AppContext.BaseDirectory, "libGiveMetal.dylib");
        bool enabled = OperatingSystem.IsMacOS() && File.Exists(bridge);
        var cache = enabled && remaining.Values.Any(n => n > Placement.ShortMinimum)
            ? PlacementCache.Open(package, baseline.Image, bridge) : null;
        var history = new Dictionary<int, PlacementCache.Timing>();
        var measured = new Dictionary<int, PlacementCache.Timing>();
        Console.Error.WriteLine(enabled ? "Using CPU. Measuring repeated shapes." : "Using CPU. Metal unavailable.");
        // Conservative cold estimate for the first shape. Replace it with
        // the last actual setup including the first dispatch on this host.
        long startup = Stopwatch.Frequency / 20;
        int cpuCount = 0, gpuCount = 0, checks = 0;
        try
        {
            for (int i = 0; i < paths.Length; ++i)
            {
                int left = --remaining[lengths[i]];
                var data = Read(paths[i]);
                byte[][] buffers = [data];
                Placement? shape = null;
                if (enabled && data.Length != 0 && data.Length == lengths[i] &&
                    (groups == null || data.Length % groups.Stride == 0) &&
                    !shapes.TryGetValue(data.Length, out shape) && shapes.Count < maxShapes &&
                    left >= Placement.ShortMinimum)
                {
                    cache?.Load(data.Length, history);
                    var prior = PlacementEstimate.Find(data.Length, history);
                    if (prior != null || left >= Placement.MinimumRemaining)
                    {
                        shapes.Add(data.Length, shape = new Placement(prior));
                        if (cache != null || prior != null)
                            Console.Error.WriteLine($"Placement bytes={data.Length} history={prior?.Evidence ?? "miss"}");
                    }
                }

                Answer answer;
                if (shape == null)
                {
                    answer = cpu(buffers);
                    cpuCount++;
                }
                else
                {
                    // Never catch baseline errors, invalid device replies,
                    // comparison failures or writes as accelerator outages.
                    bool probe = shape.ShouldProbe(left, startup);
                    bool useGpu = !probe && shape.UseGpu;
                    answer = default;
                    long cpuTicks = 0;
                    if (!useGpu)
                    {
                        long start = Stopwatch.GetTimestamp();
                        answer = cpu(buffers);
                        cpuTicks = Stopwatch.GetTimestamp() - start;
                        cpuCount++;
                        if (!probe && answer.Status == 0) shape.RecordCpu(cpuTicks);
                    }
                    if (useGpu || (probe && answer.Status == 0))
                    {
                        try
                        {
                            if (useGpu)
                            {
                                answer = shape.RunGpu(data);
                                gpuCount++;
                            }
                            else
                            {
                                var sample = shape.Compare(Prepare, data, answer, cpuTicks, left, ref startup);
                                if (sample is { Valid: true })
                                {
                                    history[data.Length] = measured[data.Length] = sample;
                                    // A previous length may have completed its first trial
                                    // while other lengths were still collecting CPU timings.
                                    foreach (var (size, other) in shapes)
                                        if (size != data.Length) other.Consider(size, history);
                                }
                                checks++;
                            }
                        }
                        catch (Exception e) when (e is NotSupportedException or DllNotFoundException
                            or EntryPointNotFoundException or BadImageFormatException)
                        {
                            enabled = false;
                            Console.Error.WriteLine($"Using CPU. Metal disabled for this run. {e.Message}");
                            if (useGpu)
                            {
                                answer = cpu(buffers);
                                cpuCount++;
                            }
                        }
                    }
                }
                Write(sink, answer, transform);
            }
        }
        finally
        {
            foreach (var state in shapes.Values) state.Dispose();
        }
        if (enabled) cache?.Save(measured);
        foreach (var (size, shape) in shapes)
        {
            if (!shape.Opened && enabled)
                Console.Error.WriteLine($"Placement bytes={size} choice=cpu reason={shape.CpuReason}");
        }
        Console.Error.WriteLine($"Placement cpu={cpuCount} metal={gpuCount} checkedTrials={checks}");
        return 0;
    }

    // The CPU baseline has its own worker selection. Let it settle before
    // measuring a competing device. All costs are host wall time.
    private sealed class Placement(PlacementEstimate? prior) : IDisposable
    {
        private const int Warm = 24, Review = 96;
        private const int Trials = PlacementCache.FullTrials, Confirm = PlacementCache.ConfirmationTrials;
        internal const int ShortMinimum = Confirm + 4;
        internal const int MinimumRemaining = Trials + Trials + 8;
        private readonly long[] cpu = new long[Trials], gpu = new long[Trials];
        private int successes, samples, remainingToReview;
        private long trialCost, setup, cpuBaseline;
        private int losses;
        private int target = Trials;
        private PlacementEstimate? hint = prior;
        private ILoopDevice? session;
        internal bool UseGpu { get; private set; }
        internal bool Opened => session != null;
        internal string CpuReason => hint is { Faster: false } ? "prior-cpu" :
            hint != null ? "prior-setup-cost" : "insufficient-repeated-work";

        internal void Consider(int size, Dictionary<int, PlacementCache.Timing> history)
        {
            if (Opened || history.ContainsKey(size) || successes >= Warm) return;
            hint = PlacementEstimate.Find(size, history);
            if (hint != null)
            {
                remainingToReview = 0;
                Console.Error.WriteLine($"Placement bytes={size} history={hint.Evidence} inProcess=true");
            }
        }

        internal void RecordCpu(long ticks)
        {
            cpu[successes++ % Trials] = ticks;
            // An extended wait should not hide a sustained CPU slowdown.
            if (remainingToReview > Review && successes % Trials == 0 && Median(cpu) > 1.5 * cpuBaseline)
                remainingToReview = 0;
        }

        internal bool ShouldProbe(int left, long startup)
        {
            if (samples != 0 || (session != null && remainingToReview == 0))
                return left >= target - samples;
            if (remainingToReview > 0)
            {
                remainingToReview--;
                return false;
            }
            if (hint is { } previous)
            {
                // Recover setup and three new comparisons in this batch.
                // A prior win still needs live paired measurements.
                if (previous.Faster && left >= ShortMinimum &&
                    (previous.Cpu - previous.Metal) * (double)(left - Confirm) >
                        previous.Startup + Confirm * previous.Metal)
                {
                    target = Confirm;
                    return true;
                }
                // Don't refresh the timestamp by reading. Reconsider a CPU
                // choice on sustained slowdown or a long enough stream.
                if (successes < Review && (successes < Trials || Median(cpu) <= 1.5 * previous.Cpu))
                    return false;
                hint = null;
            }
            if (successes < Trials || left < Trials + 8) return false;
            long estimate = Median(cpu);
            // An unusually slow stream needn't wait for the usual warmup.
            // Never open a device unless even a 2x speedup could pay for
            // setup. A later window may still qualify if CPU costs change.
            if (successes < Warm && estimate < Stopwatch.Frequency / 100) return false;
            if (estimate * (double)left < 2.0 * startup)
            {
                remainingToReview = 16;
                return false;
            }
            return true;
        }

        internal Answer RunGpu(byte[] input) => session!.Invoke(input);

        internal PlacementCache.Timing? Compare(Func<int, ILoopDevice> prepare, byte[] input, Answer expected, long cpuTicks, int left, ref long startup)
        {
            long start = Stopwatch.GetTimestamp();
            if (session == null)
            {
                hint = null;
                session = prepare(input.Length);
                expected.Check(session.Invoke(input));
                startup = setup = trialCost = Stopwatch.GetTimestamp() - start;
                return null;
            }
            var actual = session.Invoke(input);
            gpu[samples] = Stopwatch.GetTimestamp() - start;
            expected.Check(actual);
            trialCost += Stopwatch.GetTimestamp() - start;
            cpu[samples++] = cpuTicks;
            if (samples != target) return null;

            long c = Median(cpu, target), g = Median(gpu, target);
            int wins = 0;
            for (int i = 0; i < target; ++i)
                if (gpu[i] < cpu[i]) wins++;
            // Require both a robust lead and enough future calls to cover
            // this trial, including compilation, copies and synchronization.
            var measured = new PlacementCache.Timing(c, g, setup, wins, target);
            UseGpu = measured.Faster && (c - g) * (double)left > trialCost;
            double us = 1e6 / Stopwatch.Frequency;
            Console.Error.WriteLine($"Placement bytes={input.Length} choice={(UseGpu ? "metal" : "cpu")} " +
                $"cpuUs={c*us:F2} metalUs={g*us:F2} wins={wins}/{target} trialUs={trialCost*us:F2} remaining={left}");
            target = Trials;
            // After two clear CPU wins, space out further comparisons in
            // proportion to their cost. Aim to spend at most 5% on probes,
            // with a bounded delay even when the GPU is severely contended.
            losses = wins == 0 && g > c ? Math.Min(2, losses + 1) : 0;
            cpuBaseline = c;
            remainingToReview = losses < 2 || c <= 0 ? Review :
                (int)Math.Clamp(Math.Ceiling(20.0 * trialCost / c), Review, 16 * Review);
            trialCost = 0;
            samples = 0;
            return measured;
        }

        private static long Median(long[] values, int count = Trials)
        {
            Span<long> copy = stackalloc long[count];
            values.AsSpan(0, count).CopyTo(copy);
            copy.Sort();
            return copy[count/2];
        }

        public void Dispose() => session?.Dispose();
    }
}
