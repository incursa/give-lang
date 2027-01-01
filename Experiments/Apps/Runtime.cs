// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace Monad.Apps;

public sealed record Outcome(string State, int? Value = null, string? Error = null);
public sealed record Transition(string Kind, string Id, string? Resource, int? Value, string? Error, double Ms);
public sealed record Report(int? Result, bool Success, List<Transition> Events);
public sealed record Settings(string? Fail = null, string? IgnoreCancel = null, int MaxReads = 256);

/// <summary>One owner for state transitions. Providers can complete concurrently.
/// A request to stop is advisory. Only the provider can acknowledge it.</summary>
internal static class Runtime
{
    internal delegate Task<int> Provider(Input input, int value, CancellationToken token);
    internal delegate Task<int> Writer(string resource, int value);
    private sealed class Pending(Node site, CancellationTokenSource stop, Task<Outcome> work, bool delayed)
    {
        public Node Site { get; } = site;
        public CancellationTokenSource Stop { get; } = stop;
        public Task<Outcome> Work { get; } = work;
        public Task<Outcome> Completion { get; private set; } = work;
        public bool HoldsSlot { get; set; } = delayed;

        // CancelAsync marks the token immediately but runs arbitrary provider callbacks
        // off the scheduler. A callback may itself depend on another read progressing.
        public void RequestStop() => Completion = ObserveStop(Stop.CancelAsync());

        private async Task<Outcome> ObserveStop(Task notification)
        {
            try { await notification.ConfigureAwait(false); }
            catch (Exception error)
            {
                var messages = error is AggregateException aggregate
                    ? string.Join("; ", aggregate.Flatten().InnerExceptions.Select(e => e.Message))
                    : error.Message;
                var outcome = await Work.ConfigureAwait(false);
                string reason = $"cancellation callback: {messages}";
                if (outcome.State == "failed") reason += $"; provider: {outcome.Error}";
                return new("failed", Error: reason);
            }
            return await Work.ConfigureAwait(false);
        }
    }

    internal static async Task<Report> Run(Flow graph, Manifest manifest, Func<int,int,int,int> eval,
        IReadOnlyDictionary<string,int> values, Settings settings, Action<Transition>? observe = null,
        Provider? provider = null, Writer? writer = null)
    {
        if (settings.MaxReads is < 1 or > 256)
            throw new ArgumentOutOfRangeException(nameof(settings.MaxReads), "Expected 1 to 256 simultaneous delayed reads.");
        Verifier.Verify(graph);
        manifest.Validate(graph);
        var inputs = manifest.Inputs.ToDictionary(i => i.Name, StringComparer.Ordinal);
        if (inputs.Count != values.Count || !inputs.Keys.All(values.ContainsKey))
            throw new InvalidDataException("Provide one signed integer for each input.");
        if (settings.Fail is { } fault && !graph.Nodes.Any(n => n.Resource == fault))
            throw new InvalidDataException($"Unknown fault resource '{fault}'.");
        if (settings.IgnoreCancel is { } ignore && (!inputs.TryGetValue(ignore, out var input) || !input.Cancelable))
            throw new InvalidDataException("Only an opted-in read can ignore cancellation.");

        var optional = graph.Nodes.Where(n => n.Op == "read" && inputs[n.Resource!].Cancelable)
            .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var settled = new Dictionary<string, Outcome>(StringComparer.Ordinal);
        var active = new Dictionary<string, Pending>(StringComparer.Ordinal);
        var queued = new List<int>();
        bool canQueue = inputs.Values.Count(input => input.DelayMs > 0) > settings.MaxReads;
        int inFlight = 0;
        var events = new List<Transition>();
        string output = graph.Outputs["result"];
        var watch = Stopwatch.StartNew();

        void Send(string kind, Node? n = null, int? value = null, string? error = null)
        {
            var e = new Transition(kind, n?.Id ?? output, n?.Resource, value, error, watch.Elapsed.TotalMilliseconds);
            events.Add(e);
            observe?.Invoke(e);
        }
        void Finish(Node n, Outcome result)
        {
            settled.Add(n.Id, result);
            Send(result.State, n, result.Value, result.Error);
            if (n.Id == output && result.State == "ok") Send("publish", n, result.Value);
        }
        async Task<Outcome> Read(Node site, int index, CancellationToken stop)
        {
            var spec = inputs[site.Resource!];
            var token = settings.IgnoreCancel == spec.Name ? CancellationToken.None : stop;
            int value = values[spec.Name];
            try
            {
                if (provider != null) value = await provider(spec, value, token);
                else if (spec.DelayMs > 0) await Task.Delay(spec.DelayMs, token);
            }
            catch (OperationCanceledException ex) when (token.IsCancellationRequested && ex.CancellationToken == token)
            {
                return new("canceled");
            }
            catch (Exception e) { return new("failed", Error: e.Message); }
            return settings.Fail == spec.Name ? new("failed", Error: "injected") : new("ok", eval(index, value, 0));
        }

        async Task<Outcome> Write(string resource, int value)
        {
            try
            {
                var receipt = await writer!(resource, value).ConfigureAwait(false);
                return receipt == value ? new("ok", value) : new("failed", Error: "Write receipt mismatch.");
            }
            catch (Exception error) { return new("failed", Error: error.Message); }
        }

        async Task StartRead(int index)
        {
            var node = graph.Nodes[index];
            Send("start", node);
            var stop = new CancellationTokenSource();
            var work = Read(node, index, stop.Token);
            if (work.IsCompleted)
            {
                stop.Dispose();
                Finish(node, await work);
                return;
            }
            bool delayed = inputs[node.Resource!].DelayMs > 0;
            if (delayed) inFlight++;
            active.Add(node.Id, new(node, stop, work, delayed));
        }

        async Task Advance(bool readsOnly)
        {
            // Admission is independent of permission. Only a ready delayed read can
            // enter the queue. Pure work, immediate reads and writes pass it freely.
            for (int i = 0; i < graph.Nodes.Length; i++)
            {
                var n = graph.Nodes[i];
                if (readsOnly && n.Op != "read") continue;
                if (settled.ContainsKey(n.Id) || active.ContainsKey(n.Id) || queued.Contains(i)) continue;
                var state = Ready(n, settled, out int a, out int b);
                if (state == "pending") continue;
                if (state != "ready") { Finish(n, new(state)); continue; }
                if (n.Op == "read")
                {
                    if (inputs[n.Resource!].DelayMs > 0 && (inFlight >= settings.MaxReads || queued.Count != 0))
                        queued.Add(i);
                    else
                        await StartRead(i);
                    continue;
                }
                Send("start", n);
                string? error = n.Op == "write" && settings.Fail == n.Resource
                    ? "injected" : ConsoleLibrary.Failure(n.Op, a, b);
                if (error != null) { Finish(n, new("failed", Error: error)); continue; }
                int value = eval(i, a, b);
                if (n.Op != "write" || writer == null) { Finish(n, new("ok", value)); continue; }

                // A write occupies no read slot, is never eligible for demand cancellation
                // and must settle before its dependents can observe success.
                var work = Write(n.Resource!, value);
                if (work.IsCompleted) Finish(n, await work);
                else active.Add(n.Id, new(n, new CancellationTokenSource(), work, false));
            }
        }

        try
        {
            while (settled.Count < graph.Nodes.Length)
            {
                // Only a settled provider releases capacity. Cancellation cleanup still
                // participates in drain, but cannot hold a slot needed by another read.
                foreach (var read in active.Values.ToArray())
                {
                    if (!read.Work.IsCompleted) continue;
                    if (read.HoldsSlot)
                    {
                        read.HoldsSlot = false;
                        inFlight--;
                    }
                    if (!read.Completion.IsCompleted) continue;
                    active.Remove(read.Site.Id);
                    read.Stop.Dispose();
                    Finish(read.Site, await read.Completion);
                }

                // When slots can be contested, give already eligible reads the same
                // priority as the browser, ahead of reads unlocked by synchronous work.
                if (canQueue) await Advance(readsOnly: true);
                await Advance(readsOnly: false);
                if (settled.Count == graph.Nodes.Length) break;

                // Let decisions propagate through synchronous consumers before refilling
                // capacity. A never-admitted provider has no token to signal.
                var needed = optional.Count == 0 ? null : Demand.Needed(graph, settled, optional);
                if (needed != null && queued.RemoveAll(index =>
                {
                    var node = graph.Nodes[index];
                    if (!optional.Contains(node.Id) || needed.Contains(node.Id)) return false;
                    Finish(node, new("canceled", Error: "unused before start"));
                    return true;
                }) != 0) continue;

                if (queued.Count > 0 && inFlight < settings.MaxReads)
                {
                    int next = queued[0];
                    queued.RemoveAt(0);
                    await StartRead(next);
                    // A provider can finish synchronously and change the next admission.
                    continue;
                }

                if (active.Count == 0) throw new InvalidDataException("No runnable operation.");
                if (needed != null)
                {
                    foreach (var (id, read) in active)
                    {
                        if (!optional.Contains(id) || needed.Contains(id) || read.Work.IsCompleted ||
                            read.Stop.IsCancellationRequested) continue;
                        Send("cancel-request", read.Site);
                        read.RequestStop();
                    }
                }
                await Task.WhenAny(active.Values.Select(p => p.HoldsSlot ? p.Work : p.Completion));
            }
        }
        finally
        {
            // A failed event sink must not strand cooperative providers or detach
            // callbacks. Issue every request before waiting for any provider.
            foreach (var (id, read) in active)
                if (optional.Contains(id) && !read.Work.IsCompleted && !read.Stop.IsCancellationRequested)
                    read.RequestStop();
            try { await Task.WhenAll(active.Values.Select(p => p.Completion)); }
            finally
            {
                foreach (var read in active.Values) read.Stop.Dispose();
            }
        }
        int? result = settled[output].Value;
        Send("drain", value: result);
        return new(result, result.HasValue && settled.Values.All(x => x.State != "failed"), events);
    }

    private static string Ready(Node n, Dictionary<string,Outcome> settled, out int a, out int b)
    {
        a = b = 0;
        foreach (var guard in n.Guards)
        {
            if (!settled.TryGetValue(guard.Id, out var test)) return "pending";
            if (test.State != "ok") return "blocked";
            if ((test.Value != 0) != guard.Nonzero) return "skipped";
        }
        bool waiting = false;
        foreach (string id in n.Success)
        {
            if (!settled.TryGetValue(id, out var prior)) waiting = true;
            else if (prior.State is not ("ok" or "skipped")) return "blocked";
        }
        ReadOnlySpan<string> operands = n.Inputs;
        if (n.Op == "select")
        {
            if (!settled.TryGetValue(operands[0], out var test)) return "pending";
            if (test.State != "ok") return "blocked";
            operands = operands.Slice(test.Value != 0 ? 1 : 2, 1);
        }
        for (int i = 0; i < operands.Length; i++)
        {
            if (!settled.TryGetValue(operands[i], out var value)) waiting = true;
            else if (value.State != "ok") return "blocked";
            else if (i == 0) a = value.Value!.Value;
            else b = value.Value!.Value;
        }
        return waiting || !n.Order.All(settled.ContainsKey) ? "pending" : "ready";
    }
}
