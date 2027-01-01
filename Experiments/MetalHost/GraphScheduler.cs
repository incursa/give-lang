// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Monad.Library;

internal static partial class LoopCommand
{
    private enum PlacementMode { Cpu, Metal, Adaptive }

    // All wall-clock fields use the same host clock. Metal exposes the
    // actual execution interval separately from staging and completion.
    private readonly record struct Visit(int Slot, string Device, double StartUs, double EndUs,
        double? GpuStartUs, double? GpuEndUs, int Submission = 0, int Position = 0);

    private readonly record struct Transfers(long Uploaded, long Downloaded, long Reused, int DirectEdges, int Readbacks);

    private sealed record Execution(byte[]?[] Values, Visit[] Visits, double WallUs, Transfers Traffic)
    {
        internal double Overlap()
        {
            double sum = 0;
            foreach (var gpu in Visits)
                if (gpu.Position == 0 && gpu.GpuStartUs is double start && gpu.GpuEndUs is double end)
                    foreach (var cpu in Visits)
                        if (cpu.Device == "CPU")
                            sum += Math.Max(0, Math.Min(end, cpu.EndUs) - Math.Max(start, cpu.StartUs));
            return sum;
        }
    }

    private sealed partial class GraphHost : IDisposable
    {
        private readonly ByteGraph graph;
        private readonly Branch?[] stages;
        private readonly List<int>[] children;
        private readonly int[] dependencies;
        private readonly bool[] deviceConsumer;
        private readonly double[] costCpu, costGpu, rank;
        private readonly int count;
        private readonly bool automatic;
        internal bool Failed { get; private set; }

        internal GraphHost(ByteGraph graph, Kernel?[] kernels, bool automatic)
        {
            this.graph = graph;
            this.automatic = automatic;
            count = graph.Nodes.Length;
            children = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
            dependencies = new int[count];
            stages = kernels.Select(k => k == null ? null : new Branch(k)).ToArray();
            costCpu = new double[count];
            costGpu = new double[count];
            rank = new double[count];
            for (int i = 0; i < count; i++)
                foreach (int source in graph.Nodes[i].Sources)
                    if (source >= graph.InputCount)
                    {
                        // Preserve duplicate operands in a join. Each incoming
                        // edge gets one notification from the single producer.
                        children[source - graph.InputCount].Add(i);
                        dependencies[i]++;
                    }
            // A leaf or an input to CPU-only joins has no possible Metal
            // successor. Its one inevitable host copy can overlap CPU work.
            deviceConsumer = children.Select(edges => edges.Any(i => stages[i] != null)).ToArray();
        }

        public void Dispose()
        {
            foreach (var stage in stages) stage?.Dispose();
        }

        private static bool Outage(Exception e) => e is NotSupportedException or DllNotFoundException
            or EntryPointNotFoundException or BadImageFormatException;

        private void Disable(Exception e)
        {
            // A concurrent CPU lane may still be reading a completed Metal
            // slot. Keep every session alive until both lanes have drained.
            Failed = true;
            Console.Error.WriteLine($"Metal disabled for this run. {e.Message}");
        }

        private void Open(int[] sizes)
        {
            _ = Session.HostTime();
            submission = new();
            metalGroups = MetalGroups();
            for (int i = 0; i < count; i++)
                stages[i]?.Open(sizes[graph.InputCount+i]);
        }

        private void Learn(Visit[][] cpu, Visit[][] gpu)
        {
            // Longest remaining dependency chain, using observed durations.
            // Device durations include staging when needed. The full-graph
            // comparison also includes joining and publishing host values.
            for (int i = count-1; i >= 0; i--)
            {
                double Median(Visit[][] runs) => runs.Select(x => x[i].EndUs - x[i].StartUs)
                    .Order().ElementAt(runs.Length/2);
                costCpu[i] = Median(cpu);
                costGpu[i] = stages[i] == null ? double.PositiveInfinity : Median(gpu);
                rank[i] = Math.Min(costCpu[i], costGpu[i]) +
                    (children[i].Count == 0 ? 0 : children[i].Max(child => rank[child]));
            }
            adaptiveGroups = AdaptiveGroups(gpu);
        }

        private long generation;
        private Session.Submission? submission;
        private int[][] metalGroups = [], adaptiveGroups = [];
        private double[] groupCpu = [], groupGpu = [];

        // A transform has one input. Transforms at the same join depth
        // can share a command, even across branches or different extents.
        // Complete all its CPU joins before the next level.
        private int[][] MetalGroups()
        {
            var depth = new int[graph.InputCount + count];
            for (int i = 0; i < count; i++)
                depth[graph.InputCount+i] = graph.Nodes[i].Sources.Max(s => depth[s])
                    + (stages[i] == null ? 1 : 0);
            var groups = new List<int[]>();
            foreach (var level in Enumerable.Range(0, count).GroupBy(i => depth[graph.InputCount+i]).OrderBy(g => g.Key))
            {
                foreach (int i in level.Where(i => stages[i] == null)) groups.Add([i]);
                groups.AddRange(level.Where(i => stages[i] != null).Chunk(Session.Submission.Limit));
            }
            return [.. groups];
        }

        // Only reserve descendants of this ready seed. They have no other
        // prerequisite and cannot already have been claimed by the CPU.
        // Independent ready work remains available on the other lane.
        private int[][] AdaptiveGroups(Visit[][] runs)
        {
            var marginal = Enumerable.Range(0, count).Select(i =>
                runs.Select(r => r[i].GpuEndUs - r[i].GpuStartUs).Order().ElementAt(runs.Length/2)
                ?? double.PositiveInfinity).ToArray();
            groupCpu = (double[])costCpu.Clone();
            groupGpu = (double[])costGpu.Clone();
            return Enumerable.Range(0, count).Select(seed =>
            {
                var group = new List<int> { seed };
                for (int j = 0; j < group.Count; j++)
                    foreach (int child in children[group[j]])
                        if (group.Count < Session.Submission.Limit && stages[child] != null &&
                            marginal[child] > 0 && marginal[child] < costCpu[child])
                        {
                            group.Add(child);
                            // Pay the host cost once. Compare this offer to the
                            // same work on CPU, then time the complete policy.
                            groupCpu[seed] += costCpu[child];
                            groupGpu[seed] += marginal[child];
                        }
                return group.ToArray();
            }).ToArray();
        }

        private Execution Run(byte[][] inputs, PlacementMode mode, Execution? reference = null, bool staged = false, bool group = true)
        {
            group &= !staged;
            long start = Stopwatch.GetTimestamp();
            int first = graph.InputCount;
            var values = new byte[]?[first+count];
            inputs.CopyTo(values, 0);
            var visits = new Visit[count];
            bool metalClock = mode != PlacementMode.Cpu;
            long ticket = checked(++generation);
            var owners = metalClock ? new Session?[first+count] : null;
            long uploaded = 0, downloaded = 0, eagerBytes = 0, reused = 0;
            int directEdges = 0, readbacks = 0, eagerReads = 0;
            double origin = metalClock ? Session.HostTime() : 0;
            double Now() => metalClock ? (Session.HostTime()-origin)*1e6 :
                Stopwatch.GetElapsedTime(start).TotalMicroseconds;

            // For slots with possible GPU consumers only the CPU lane and
            // publication create host copies. A concurrent Metal reader
            // always uses the immutable owner, even after a host copy.
            byte[] HostValue(int slot)
            {
                if (values[slot] is { } bytes) return bytes;
                var owner = owners?[slot] ?? throw new InvalidDataException("Missing graph value.");
                var copy = owner.Materialize(ticket);
                downloaded += copy.Length;
                readbacks++;
                return values[slot] = copy;
            }

            void Cpu(int i)
            {
                var node = graph.Nodes[i];
                int slot = first+i;
                var stage = stages[i];
                double begin = Now();
                var data = HostValue(node.Sources[0]);
                values[slot] = stage == null
                    ? Monad.Runtime.Library.ConcatBytes(data, HostValue(node.Sources[1]))
                    : stage.Cpu(data).Bytes!;
                visits[i] = new(slot, "CPU", begin, Now(), null, null);
            }

            int submissions = 0;
            void Metal(ReadOnlySpan<int> batch)
            {
                double begin = Now();
                double from, to;
                try
                {
                    if (batch.Length == 1)
                    {
                        int i = batch[0], source = graph.Nodes[i].Sources[0];
                        var parent = owners![source];
                        stages[i]!.Gpu.Produce(ticket, parent, parent == null ? values[source] : null, out from, out to);
                    }
                    else
                    {
                        try
                        {
                            for (int j = 0; j < batch.Length; j++)
                            {
                                int i = batch[j], source = graph.Nodes[i].Sources[0];
                                var parent = batch[..j].Contains(source-first)
                                    ? stages[source-first]!.Gpu : owners![source];
                                submission!.Add(j, stages[i]!.Gpu, parent, parent == null ? values[source] : null);
                            }
                            submission!.Run(batch.Length, ticket, out from, out to);
                        }
                        finally { submission!.Release(); }
                    }
                }
                catch (Exception e) when (automatic && Outage(e))
                {
                    Disable(e);
                    throw new DeviceLostException();
                }

                // Publish only after every encoder completed and every
                // control word passed. One measured interval per command.
                submissions++;
                foreach (int i in batch)
                {
                    int source = graph.Nodes[i].Sources[0], slot = first+i;
                    var device = stages[i]!.Gpu;
                    if (owners![source] == null) uploaded += device.Length;
                    else
                    {
                        reused += device.Length;
                        directEdges++;
                    }
                    if (!staged && deviceConsumer[i])
                        owners[slot] = device;
                    else
                    {
                        values[slot] = device.Materialize(ticket);
                        eagerBytes += device.Length;
                        eagerReads++;
                    }
                }
                double end = Now();
                for (int j = 0; j < batch.Length; j++)
                {
                    int slot = first+batch[j];
                    visits[batch[j]] = new(slot, "Metal", begin, end, (from-origin)*1e6,
                        (to-origin)*1e6, submissions, j);
                }
            }

            try
            {
                if (mode == PlacementMode.Adaptive)
                    Schedule(Cpu, Metal, Now, group);
                else if (mode == PlacementMode.Metal && group)
                    foreach (var batch in metalGroups)
                    {
                        if (!Failed && stages[batch[0]] != null)
                        {
                            try { Metal(batch); continue; }
                            catch (DeviceLostException) { }
                        }
                        foreach (int i in batch) Cpu(i);
                    }
                else
                    for (int i = 0; i < count; i++)
                    {
                        if (mode == PlacementMode.Metal && !Failed && stages[i] != null)
                        {
                            try { Metal([i]); continue; }
                            catch (DeviceLostException) { }
                        }
                        Cpu(i);
                    }
                foreach (int output in graph.Outputs) HostValue(output);
                double wall = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                // Verify hidden intermediates before any session is reused.
                // Compare in shared storage without allocating a result array.
                if (reference != null)
                    for (int slot = first; slot < values.Length; slot++)
                    {
                        var expected = reference.Values[slot]!;
                        bool matches = values[slot] is { } bytes ? bytes.AsSpan().SequenceEqual(expected)
                            : owners![slot]!.Matches(ticket, expected);
                        if (!matches) throw new InvalidDataException($"CPU and Metal disagree at graph slot {slot}.");
                    }
                return new(values, visits, wall, new(uploaded, downloaded + eagerBytes, reused, directEdges, readbacks + eagerReads));
            }
            finally
            {
                if (Failed) Dispose();
            }
        }

        private sealed class DeviceLostException : Exception;

        // One lane for CPU (its kernel may itself use workers) and one for
        // the device. Both publish completions immediately under the same
        // lock. Neither holds the lock while doing work or waiting on Metal.
        private void Schedule(Action<int> cpu, Action<ReadOnlySpan<int>> metal, Func<double> now, bool group)
        {
            var pending = (int[])dependencies.Clone();
            var ready = new List<int>();
            for (int i = 0; i < count; i++) if (pending[i] == 0) ready.Add(i);
            double[] freeAt = [0, 0];
            int remaining = count;
            ExceptionDispatchInfo? fault = null;
            bool offline = false;
            var cpuOffer = group ? groupCpu : costCpu;
            var gpuOffer = group ? groupGpu : costGpu;
            int Pick(bool gpu)
            {
                double t = now();
                // A GPU job can be worthwhile even when it loses a solo
                // race. Compare against the queued CPU work and offer the
                // device the job with the largest relative advantage. Both
                // lanes see the same offer until one reserves a slot.
                int offer = -1;
                double cpuFree = Math.Max(0, freeAt[0]-t);
                double gpuFree = Math.Max(0, freeAt[1]-t);
                if (!offline && freeAt[1] == 0 && ready.Count > 1)
                {
                    double queued = cpuFree;
                    foreach (int i in ready) queued += cpuOffer[i];
                    double bestRatio = 0;
                    foreach (int i in ready)
                    {
                        if (gpuOffer[i] >= queued) continue;
                        double ratio = cpuOffer[i] / Math.Max(0.01, gpuOffer[i]);
                        if (ratio > bestRatio) (offer,bestRatio) = (i,ratio);
                    }
                }
                int best = -1;
                foreach (int i in ready)
                {
                    bool useGpu = !offline && (i == offer || gpuFree + gpuOffer[i] < cpuFree + cpuOffer[i]);
                    if (useGpu == gpu && (best < 0 || rank[i] > rank[best])) best = i;
                }
                if (best >= 0)
                {
                    ready.Remove(best);
                    freeAt[gpu ? 1 : 0] = t + (gpu ? gpuOffer[best] : costCpu[best]);
                }
                return best;
            }

            void Complete(int i, ReadOnlySpan<int> batch)
            {
                remaining--;
                foreach (int child in children[i])
                    if (--pending[child] == 0 && !batch.Contains(child)) ready.Add(child);
            }

            void Lane(bool gpu)
            {
                try
                {
                    while (true)
                    {
                        int i;
                        lock (ready)
                        {
                            while (true)
                            {
                                if (fault != null || remaining == 0 || gpu && offline) return;
                                i = Pick(gpu);
                                if (i >= 0) break;
                                Monitor.Wait(ready);
                            }
                            // Reserving a lane can make a ready peer cheaper
                            // on the opposite device.
                            Monitor.PulseAll(ready);
                        }
                        ReadOnlySpan<int> batch = gpu && group ? adaptiveGroups[i] : [];
                        try
                        {
                            if (!gpu) cpu(i);
                            else if (group) metal(batch);
                            else metal([i]);
                        }
                        catch (DeviceLostException)
                        {
                            lock (ready)
                            {
                                offline = true;
                                ready.Add(i);
                                Monitor.PulseAll(ready);
                            }
                            return;
                        }
                        lock (ready)
                        {
                            freeAt[gpu ? 1 : 0] = 0;
                            if (batch.IsEmpty) Complete(i, []);
                            else foreach (int member in batch) Complete(member, batch);
                            Monitor.PulseAll(ready);
                        }
                    }
                }
                catch (Exception e)
                {
                    lock (ready)
                    {
                        fault ??= ExceptionDispatchInfo.Capture(e);
                        Monitor.PulseAll(ready);
                    }
                }
            }

            var worker = Task.Run(() => Lane(true));
            Lane(false);
            worker.GetAwaiter().GetResult();
            fault?.Throw();
        }
    }
}
