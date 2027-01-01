// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;
using Monad.Library;

namespace Monad.AcceleratorHost;

internal enum Mode { Cpu, Device, Compare, Automatic }

internal sealed class GraphRunner(GraphPlan plan, IByteDevice? device = null, TimeProvider? clock = null)
{
    private readonly TimeProvider timer = clock ?? TimeProvider.System;
    private readonly ByteGraph graph = plan.Graph;
    private readonly AdaptivePlacement placement = new(plan.Graph);
    private DeviceOutage? outage;
    private bool Available => device != null && outage == null;
    private bool retired;
    private int running;

    internal GraphResult Run(byte[][] inputs, Mode mode, CancellationToken token = default,
        long? maxIterations = null, Func<int, int, Decision>? choose = null, int remaining = int.MaxValue)
    {
        if (Interlocked.Exchange(ref running, 1) != 0)
            throw new InvalidOperationException("A graph runner owns one device queue. Finish the previous call first.");
        try
        {
            if (retired) throw new InvalidOperationException("Discard this runner after a device error.");
            if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
            if (remaining < 0) throw new ArgumentOutOfRangeException(nameof(remaining));
            bool learn = mode == Mode.Automatic && choose == null && Available;
            choose ??= (slot, bytes) => placement.Select(slot, bytes, remaining);
            var result = RunCore((byte[][])inputs.Clone(), mode, token, maxIterations, choose);
            if (learn && Available && result.Status == 0) placement.Record(result.Visits, remaining);
            return result;
        }
        finally { Volatile.Write(ref running, 0); }
    }

    private GraphResult RunCore(byte[][] inputs, Mode mode, CancellationToken token, long? maxIterations,
        Func<int, int, Decision> choose)
    {
        token.ThrowIfCancellationRequested();
        long start = timer.GetTimestamp();
        TimeSpan Now() => timer.GetElapsedTime(start);
        int first = graph.InputCount, count = graph.Nodes.Length;
        var sizes = plan.Extents(inputs, maxIterations, out var rejection);
        if (sizes == null)
            return new(5, graph.Outputs.Select(_ => Array.Empty<byte>()).ToArray(), [], Now(), Now())
                { Rejection = rejection, Outage = outage };
        if (mode is Mode.Device or Mode.Compare && !Available)
            throw new DeviceUnavailableException(outage?.Failure ?? DeviceFailure.Unavailable,
                outage == null ? "A working device is required." :
                    $"Device disabled after {outage.Failure} at slot {outage.Slot}.",
                stage: outage?.Stage, nativeStatus: outage?.NativeStatus);

        var values = new byte[sizes.Length][];
        for (int i = 0; i < first; i++) values[i] = (byte[])inputs[i].Clone();
        var decisions = new Decision[count];
        var visits = new Visit[count];
        for (int i = 0; i < count; i++)
        {
            int size = sizes[first + i];
            decisions[i] = graph.Nodes[i].Transform == null ? new(Route.Cpu, "checked join") :
                mode switch
                {
                    Mode.Cpu => new(Route.Cpu, "CPU requested"),
                    Mode.Device => new(Route.Device, "device requested"),
                    Mode.Compare => new(Route.Compare, "comparison requested"),
                    Mode.Automatic when !Available => new(Route.Cpu, outage == null ? "device unavailable" : "device offline"),
                    Mode.Automatic when size == 0 => new(Route.Cpu, "empty input"),
                    Mode.Automatic => choose(first + i, size),
                    _ => throw new ArgumentOutOfRangeException(nameof(mode))
                };
            if (!Enum.IsDefined(decisions[i].Route))
                throw new InvalidDataException($"Unknown placement route at slot {first + i}.");
        }
        var planning = Now();

        // Each submission is one indivisible, length-preserving transform.
        // Never expose a partially filled buffer to a dependent or the caller.
        byte[]? Execute(int i, bool onDevice)
        {
            token.ThrowIfCancellationRequested();
            int slot = first + i;
            var node = graph.Nodes[i];
            var choice = decisions[i];
            var route = onDevice ? choice.Route : Route.Cpu;
            var reason = route == choice.Route ? choice.Reason : "device offline";
            var prior = visits[i];
            var begin = Now();
            byte[]? result = null;
            TimeSpan cpu = default, elapsed = default;
            Completion? transfer = null;
            if (route != Route.Device)
            {
                result = plan.Cpu(i, values);
                cpu = Now() - begin;
                token.ThrowIfCancellationRequested();
            }
            if (onDevice)
            {
                var input = values[node.Sources[0]];
                var mark = Now();
                var staged = new byte[input.Length];
                Completion done;
                try
                {
                    done = device!.Execute(node.Transform!, input, staged, token);
                }
                catch (Exception error)
                {
                    try { device!.Drain(); }
                    catch { retired = true; throw; }
                    if (error is not DeviceUnavailableException failure)
                    {
                        if (error is not OperationCanceledException canceled ||
                            canceled.CancellationToken != token || !token.IsCancellationRequested) retired = true;
                        throw;
                    }
                    // Keep a small cause for later calls. Do not retain the
                    // exception, driver build log or any staged data.
                    outage = new(slot, failure.Failure, failure.Stage, failure.NativeStatus);
                    token.ThrowIfCancellationRequested();
                    if (mode != Mode.Automatic)
                        throw new DeviceUnavailableException(failure.Failure,
                            $"Device {failure.Failure} at slot {slot}. {failure.Message}", failure,
                            failure.Stage, failure.NativeStatus);
                    var end = Now();
                    visits[i] = new(slot, Route.Cpu, "device outage", input.Length, begin, end,
                        cpu, end - mark, null, failure.Failure) { Planned = choice };
                    // A comparison already has a private CPU result. Otherwise
                    // leave this slot missing for the CPU lane to claim once.
                    return result;
                }
                elapsed = Now() - mark;
                // A cancellation can coincide with a bad completion. Quarantine
                // the queue before propagating cancellation to the caller.
                bool invalid = done.Status != 0 || done.Produced != staged.Length;
                bool mismatch = !invalid && result != null && !result.AsSpan().SequenceEqual(staged);
                if (invalid || mismatch) retired = true;
                token.ThrowIfCancellationRequested();
                if (invalid)
                    throw new InvalidDataException($"Invalid device completion at slot {slot}. " +
                        $"Status {done.Status}, produced {done.Produced} of {staged.Length} bytes.");
                if (mismatch)
                    throw new InvalidDataException($"CPU and device disagree at slot {slot}.");
                transfer = done;
                result ??= staged;
            }
            visits[i] = new(slot, route, prior?.Reason ?? reason, sizes[slot], prior?.Start ?? begin, Now(),
                cpu, prior?.Device ?? elapsed, transfer, prior?.Failure) { Planned = choice };
            return result;
        }

        // Comparisons intentionally run serially. Another transform must not
        // contend with the reference or the device sample being measured.
        if (!decisions.Any(d => d.Route == Route.Device) || !decisions.Any(d => d.Route == Route.Cpu)
            || decisions.Any(d => d.Route == Route.Compare))
        {
            for (int i = 0; i < count; i++)
            {
                var value = Execute(i, Available && decisions[i].Route != Route.Cpu);
                values[first + i] = value ?? Execute(i, false)!;
            }
        }
        else Schedule(graph, values, decisions, Execute, token);
        token.ThrowIfCancellationRequested();
        return new(0, graph.Outputs.Select(slot => values[slot]).ToArray(), visits, planning, Now())
            { Outage = outage };
    }

    // One writer per lane. The gate publishes finished slots and transfers
    // all uncompleted device work to the CPU only after a successful drain.
    internal static void Schedule(ByteGraph graph, byte[][] values, Decision[] decisions, Func<int, bool, byte[]?> execute,
        CancellationToken token)
    {
        bool offline = false;
        int first = graph.InputCount, remaining = graph.Nodes.Length;
        var gate = new object();
        ExceptionDispatchInfo? fault = null;
        int Ready(bool gpu)
        {
            for (int i = 0; i < decisions.Length; i++)
                if (values[first + i] == null && gpu == (!offline && decisions[i].Route == Route.Device)
                    && graph.Nodes[i].Sources.All(s => values[s] != null)) return i;
            return -1;
        }

        void Lane(bool gpu)
        {
            try
            {
                while (true)
                {
                    int i;
                    lock (gate)
                    {
                        while (true)
                        {
                            if (fault != null || remaining == 0 || gpu && offline) return;
                            token.ThrowIfCancellationRequested();
                            i = Ready(gpu);
                            if (i >= 0) break;
                            Monitor.Wait(gate);
                        }
                    }
                    var result = execute(i, gpu);
                    lock (gate)
                    {
                        if (result == null) offline = true;
                        else
                        {
                            values[first + i] = result;
                            remaining--;
                        }
                        Monitor.PulseAll(gate);
                    }
                }
            }
            catch (Exception error)
            {
                lock (gate)
                {
                    // A cancellation on one lane must not conceal an
                    // unconfirmed drain or other fault on the other lane.
                    if (fault == null || fault.SourceException is OperationCanceledException &&
                        error is not OperationCanceledException)
                        fault = ExceptionDispatchInfo.Capture(error);
                    Monitor.PulseAll(gate);
                }
            }
        }

        var worker = Task.Run(() => Lane(true));
        Lane(false);
        worker.GetAwaiter().GetResult();
        fault?.Throw();
    }
}
