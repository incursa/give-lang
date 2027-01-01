// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Library;

internal static partial class LoopCommand
{
    private sealed partial class GraphHost
    {
        private static readonly PlacementMode[] Modes = Enum.GetValues<PlacementMode>();
        // Give the CIL worker policy a chance to settle before measuring
        // the benefit of splitting across processors.
        private const int Warm = 24, Samples = 5;
        internal const int Minimum = Warm + Samples + 11;
        private readonly List<Visit[]> cpuSamples = [];
        private readonly List<double> cpuTime = [];
        private PlacementMode choice;
        private int calls;
        private bool decided;
        private int overlapCount, adaptiveCount;

        private static double Middle(IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            return (sorted[(sorted.Length-1)/2] + sorted[sorted.Length/2])/2;
        }

        private void Observe(Execution result)
        {
            cpuSamples.Add(result.Visits);
            cpuTime.Add(result.WallUs);
        }

        private void Calibrate(byte[][] inputs, Execution reference)
        {
            // Validate intermediates as well as results. Never infer similarity
            // between devices from matching final checksums.
            var gpu = new Visit[Samples][];
            for (int i = -1; i < Samples; i++)
            {
                var answer = Run(inputs, PlacementMode.Metal, reference, group:false);
                if (Failed) return;
                if (i >= 0) gpu[i] = answer.Visits;
            }
            Learn([.. cpuSamples], gpu);
        }

        // Start with a mirrored pair. Complete the other permutations for
        // closer contests so every plan runs twice in each position.
        private static readonly PlacementMode[][] Orders = [
            [PlacementMode.Cpu, PlacementMode.Metal, PlacementMode.Adaptive],
            [PlacementMode.Adaptive, PlacementMode.Metal, PlacementMode.Cpu],
            [PlacementMode.Metal, PlacementMode.Cpu, PlacementMode.Adaptive],
            [PlacementMode.Adaptive, PlacementMode.Cpu, PlacementMode.Metal],
            [PlacementMode.Cpu, PlacementMode.Adaptive, PlacementMode.Metal],
            [PlacementMode.Metal, PlacementMode.Adaptive, PlacementMode.Cpu]
        ];

        private sealed record Candidate(string mode, double medianUs, int wins, double savedUs,
            double? breakEvenCalls, bool eligible);

        private object? ComparePlans(byte[][] inputs, int[] sizes, Execution reference, Stopwatch calibration, int? remaining)
        {
            foreach (var mode in new[] { PlacementMode.Adaptive, PlacementMode.Metal })
            {
                Run(inputs, mode, reference);
                if (Failed) return null;
            }
            var plans = new[] { PlacementMode.Metal, PlacementMode.Adaptive };
            var trials = Modes.ToDictionary(mode => mode, _ => new List<double>(Orders.Length));
            foreach (var order in Orders)
            {
                foreach (var mode in order)
                {
                    trials[mode].Add(Run(inputs, mode, reference).WallUs);
                    if (Failed) return null;
                }
                // A slow CPU pipeline can dominate the cost of learning.
                // Stop only if the slowest device time beats the fastest
                // CPU time by a factor of four, for BOTH complete policies.
                var baseline = trials[PlacementMode.Cpu];
                if (baseline.Count == 2 && plans.All(m => 4*trials[m].Max() < baseline.Min()))
                    break;
            }
            var cpu = trials[PlacementMode.Cpu];
            double cpuUs = Middle(cpu);
            static int Wins(List<double> a, List<double> b) =>
                a.Zip(b).Count(t => t.First < 0.95 * t.Second);
            bool Decisive(PlacementMode a, PlacementMode b) =>
                Middle(trials[a]) < 0.95 * Middle(trials[b]) && Wins(trials[a], trials[b]) > cpu.Count/2;
            Candidate Evaluate(PlacementMode mode, double cost)
            {
                var times = trials[mode];
                double median = Middle(times);
                int wins = Wins(times, cpu);
                // A lucky CPU stall must not bankroll a device switch.
                double saving = Math.Min(cpuUs - median, Middle(cpu.Zip(times, (a,b) => a-b)));
                double? payback = saving > 0 ? Math.Floor(cost/saving)+1 : null;
                bool eligible = wins > cpu.Count/2 && median < 0.95 * cpuUs &&
                    payback.HasValue && (remaining == null || remaining >= payback);
                return new(mode.ToString(), median, wins, saving, payback, eligible);
            }

            // Long CPU passes can cool the device between trials. For a graph
            // with real placement alternatives, compare the two qualifying
            // policies back to back in both orders. Charge this time as well.
            double initialUs = calibration.Elapsed.TotalMicroseconds;
            Dictionary<PlacementMode, double[]>? sustained = null;
            if (count > 1 && plans.All(mode => Evaluate(mode, initialUs).eligible) &&
                !Decisive(plans[0], plans[1]) && !Decisive(plans[1], plans[0]))
            {
                sustained = plans.ToDictionary(mode => mode, _ => new double[4]);
                for (int i = 0; i < 4; i++)
                    for (int j = 0; j < 2; j++)
                    {
                        var mode = plans[(i+j)%2];
                        sustained[mode][i] = Run(inputs, mode, reference).WallUs;
                        if (Failed) return null;
                    }
            }
            double extraUs = calibration.Elapsed.TotalMicroseconds;
            var candidates = plans.Select(mode => Evaluate(mode, extraUs)).ToArray();
            // Keep the initial observations too. A tie-breaker should not
            // give a single noisy burst complete control of a long stream.
            double Typical(PlacementMode mode) => sustained == null
                ? Middle(trials[mode]) : Middle(trials[mode].Concat(sustained[mode]));
            choice = plans.Where((_,i) => candidates[i].eligible)
                .OrderBy(Typical)
                .FirstOrDefault(PlacementMode.Cpu);
            return new {
                inputBytes = sizes[..graph.InputCount], cpuUs,
                metalUs = Middle(trials[PlacementMode.Metal]), adaptiveUs = Middle(trials[PlacementMode.Adaptive]),
                initialUs, extraUs, remaining, selected = choice.ToString(), candidates, trials, sustained
            };
        }

        internal Execution Single(string mode, byte[][] inputs, int[] sizes)
        {
            if (mode == "cpu") return Run(inputs, PlacementMode.Cpu);
            var calibration = Stopwatch.StartNew();
            Open(sizes);
            calibration.Stop();
            if (mode == "gpu") return Run(inputs, PlacementMode.Metal);
            var reference = Run(inputs, PlacementMode.Cpu);
            for (int i = 1; i < Warm; i++) Run(inputs, PlacementMode.Cpu);
            for (int i = 0; i < Samples; i++) Observe(Run(inputs, PlacementMode.Cpu));
            // As in auto, ordinary CPU calls do not count toward calibration.
            calibration.Start();
            Calibrate(inputs, reference);
            if (mode == "compare")
            {
                Run(inputs, PlacementMode.Metal, reference);
                var mixed = Run(inputs, PlacementMode.Adaptive, reference);
                Console.Error.WriteLine(JsonSerializer.Serialize(new {
                    verified = true, traffic = mixed.Traffic, trace = mixed.Visits, overlapUs = mixed.Overlap()
                }));
                return mixed;
            }
            var placement = ComparePlans(inputs, sizes, reference, calibration, null);
            static object Sample(Execution e) => new {
                us = e.WallUs, overlapUs = e.Overlap(), trace = e.Visits, traffic = e.Traffic
            };
            // Exercise both transport paths before rotating their order.
            Run(inputs, PlacementMode.Metal, reference, staged:true);
            Run(inputs, PlacementMode.Adaptive, reference, staged:true);
            Run(inputs, PlacementMode.Adaptive, reference, group:false);
            var samples = new List<object>();
            for (int i = 0; i < 21; i++)
                for (int j = 0; j < Modes.Length; j++)
                {
                    var strategy = Modes[(i+j)%Modes.Length];
                    Execution? control = null, again = null, reverse = null;
                    bool before = i%2 == 0;
                    if (strategy != PlacementMode.Cpu && before)
                        control = Run(inputs, strategy, reference, staged:true);
                    var answer = Run(inputs, strategy, reference, group:false);
                    if (strategy != PlacementMode.Cpu)
                    {
                        // Counterbalance device wakeup and the order of the
                        // two runs within each block, including odd round counts.
                        if (!before) control = Run(inputs, strategy, reference, staged:true);
                        if (!before) reverse = Run(inputs, strategy, reference, staged:true);
                        again = Run(inputs, strategy, reference, group:false);
                        if (before) reverse = Run(inputs, strategy, reference, staged:true);
                    }
                    // Isolate submission grouping from the earlier transfer
                    // experiment. Both sides retain buffers between operations.
                    object? commands = null;
                    if (strategy != PlacementMode.Cpu)
                    {
                        object Timed(bool group) => Sample(Run(inputs, strategy, reference, group:group));
                        var first = Timed(before);
                        var second = Timed(!before);
                        var third = Timed(!before);
                        var fourth = Timed(before);
                        commands = new { groupedFirst = before, trials = new[] { first, second, third, fourth } };
                    }
                    samples.Add(new { commands, mode = strategy.ToString(), us = answer.WallUs,
                        overlapUs = answer.Overlap(), trace = answer.Visits, traffic = answer.Traffic,
                        staged = control == null ? null : Sample(control),
                        second = again == null ? null : new { resident = Sample(again),
                            staged = Sample(reverse!), stagedFirst = !before } });
                }
            Console.WriteLine(JsonSerializer.Serialize(new { sizes, placement, samples }));
            return reference;
        }

        internal Execution Next(byte[][] inputs, int[] sizes, int remaining)
        {
            calls++;
            if (calls <= Warm+Samples)
            {
                var answer = Run(inputs, PlacementMode.Cpu);
                if (calls > Warm) Observe(answer);
                return answer;
            }
            if (!decided)
            {
                decided = true;
                var reference = Run(inputs, PlacementMode.Cpu);
                double baseline = Middle(cpuTime);
                if (baseline * remaining < 100_000) return reference;
                var calibration = Stopwatch.StartNew();
                try { Open(sizes); }
                catch (Exception e) when (Outage(e)) { Disable(e); Dispose(); return reference; }
                Calibrate(inputs, reference);
                if (Failed) return reference;
                var report = ComparePlans(inputs, sizes, reference, calibration, remaining);
                if (report != null) Console.Error.WriteLine(JsonSerializer.Serialize(report));
                return reference;
            }
            var result = Run(inputs, choice);
            if (choice == PlacementMode.Adaptive)
            {
                if (++adaptiveCount == 1)
                    Console.Error.WriteLine(JsonSerializer.Serialize(new { trace = result.Visits, traffic = result.Traffic }));
                if (result.Overlap() > 0) overlapCount++;
            }
            return result;
        }

        internal void Report(string key) => Console.Error.WriteLine(JsonSerializer.Serialize(new {
            shape = key, calls, adaptiveCount, overlapCount, lastChoice = Failed ? "Cpu" : choice.ToString()
        }));
    }

    private static int[]? Extents(ByteGraph graph, byte[][] inputs)
    {
        var sizes = new int[inputs.Length+graph.Nodes.Length];
        for (int i = 0; i < inputs.Length; i++) sizes[i] = inputs[i].Length;
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var sources = graph.Nodes[i].Sources;
            int extent = sizes[sources[0]];
            if (sources.Length == 2) extent += sizes[sources[1]];
            if (extent > Monad.Runtime.Library.MaxUnits) return null;
            sizes[inputs.Length+i] = extent;
        }
        return sizes;
    }

    internal static int RunGraph(string[] args)
    {
        string mode = args[0], entry = args[2];
        var tree = GiveProject.LoadStandalone(args[3]);
        bool bytes = tree.Root.Functions.Any(f => f.Name.Text == entry.Split('.').Last() &&
            f.ReturnType?.Text == "bytes");
        var bound = bytes ? new GivePackage([tree.SourceText], entries:[entry]) :
            new GivePackage([tree.SourceText], recordEntries:[entry]);
        var graph = new ByteGraph(bound.Model);
        int width = graph.InputCount;
        if (mode == "explain")
        {
            Console.WriteLine(JsonSerializer.Serialize(new {
                entry, inputs = width, nodes = graph.Nodes.Select((n,i) => new {
                    slot = i+width, sources = n.Sources, operation = n.Transform == null ? "ConcatBytes" : "Transform",
                    passes = n.Transform?.Passes ?? 0
                }), outputs = graph.Outputs
            }));
            return 0;
        }
        if ((args.Length-4)%width != 0 || mode != "auto" && args.Length != width+4)
            throw new InvalidDataException($"Expected groups of {width} files for {entry}.");
        var kernels = graph.Nodes.Select(n => n.Transform == null ? null : new Kernel(n.Transform)).ToArray();
        using var single = new GraphHost(graph, kernels, false);
        using var sink = Output();
        var paths = args[4..].Chunk(width).ToArray();
        var shapes = paths.Select(group => string.Join(',', group.Select(p => new FileInfo(p).Length))).ToArray();
        var remaining = shapes.CountBy(k => k).ToDictionary();
        var hosts = new Dictionary<string, GraphHost>();
        bool enabled = OperatingSystem.IsMacOS() && kernels.Any(k => k != null) &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "libGiveMetal.dylib"));
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                string key = shapes[i];
                int left = --remaining[key];
                var input = paths[i].Select(Read).ToArray();
                var sizes = Extents(graph,input);
                if (sizes == null)
                {
                    // All transforms are total and length preserving. Oversize
                    // concatenation is the only possible language failure.
                    if (mode == "bench") throw new InvalidDataException("InvalidValue: oversized byte join.");
                    sink.Write(Encoding.ASCII.GetBytes("5"+new string(',',graph.Outputs.Length)+"\n"));
                    continue;
                }
                Execution result;
                if (mode != "auto") result = single.Single(mode,input,sizes);
                else
                {
                    GraphHost? host = null;
                    if (enabled && key == string.Join(',',input.Select(x => x.Length)) &&
                        !hosts.TryGetValue(key, out host) && hosts.Count < 2 && left >= GraphHost.Minimum-1)
                        hosts.Add(key,host = new GraphHost(graph,kernels,true));
                    result = host == null ? single.Single("cpu",input,sizes) : host.Next(input,sizes,left);
                    if (host?.Failed == true) enabled = false;
                }
                if (mode != "bench")
                {
                    var fields = graph.Outputs.Select(slot => Convert.ToBase64String(result.Values[slot]!));
                    sink.Write(Encoding.ASCII.GetBytes("0,"+string.Join(',',fields)+"\n"));
                }
            }
            foreach (var (key,host) in hosts) host.Report(key);
            return 0;
        }
        finally
        {
            foreach (var host in hosts.Values) host.Dispose();
        }
    }
}
