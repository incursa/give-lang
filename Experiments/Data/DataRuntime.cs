// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Monad.Compiler;
using Monad.Text;

namespace Monad.Data;

/// <summary>Deferred starts definite work, Prefetch also admits safe candidates,
/// and Eager demands every enabled node even if the result has already published.</summary>
public enum DemandMode { Deferred, Prefetch, Eager }

public static class DemandPolicy
{
    public static DemandMode Parse(string name) => name switch
    {
        "deferred" => DemandMode.Deferred,
        "prefetch" => DemandMode.Prefetch,
        "eager" => DemandMode.Eager,
        _ => throw new ArgumentException("Expected deferred, prefetch or eager.")
    };
}

public sealed record DataEvent(int Index, string Kind, int Id, string? Preview = null,
    string? Error = null, int Live = 0);
public sealed record DataReport(string? Result, bool Success, DataEvent[] Events, int PeakLive);

/// <summary>One invocation owns the slot table, provider tokens and completion history.
/// History stores bounded previews. After edges inspect status without pinning values.</summary>
public static class DataRuntime
{
    public static Task<DataReport> RunAsync(DataGraph graph, string source,
        Func<string,CancellationToken,Task<string>>? read = null, Action<DataEvent>? observe = null,
        DemandMode mode = DemandMode.Deferred) =>
        RunCore(graph, source, read, observe, mode, null);

    internal static Task<DataReport> RunCore(DataGraph graph, string source,
        Func<string,CancellationToken,Task<string>>? read, Action<DataEvent>? observe,
        DemandMode mode, List<DataExplanation>? explanations)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        DataVerifier.Verify(graph);
        TextLibrary.Validate(source);
        return new Execution(graph, Emit.Cil(graph), read, observe, mode, explanations).Run(source);
    }

    private enum State { Waiting, Active, Ok, Failed, Blocked, Canceled, Skipped }
    private enum Admission { Wait, Ready, Block, Skip }

    private sealed class Pending
    {
        public readonly CancellationTokenSource Stop = new();
        public Task<string> Work { get; }

        public Pending(Func<string,CancellationToken,Task<string>>? read, string resource)
        {
            try
            {
                Work = read?.Invoke(resource, Stop.Token)
                    ?? throw new InvalidOperationException("Missing text provider.");
            }
            catch (Exception e) { Work = Task.FromException<string>(e); }
        }
        public Task? Callbacks;
        public bool Complete => Work.IsCompleted && (Callbacks?.IsCompleted ?? true);
        public Task Next => Work.IsCompleted && Callbacks != null ? Callbacks : Work;

        public void Cancel() => Callbacks ??= Stop.CancelAsync();
    }

    private static string Clip(string s) => s.Length <= 100 ? s :
        s[..(char.IsHighSurrogate(s[98]) ? 98 : 99)] + "…";

    private static string Preview(object value) => value switch
    {
        string s => Clip(s),
        int n => n.ToString(CultureInfo.InvariantCulture),
        ImmutableArray<byte> b => $"{b.Length} bytes",
        ImmutableArray<string> lines => $"{lines.Length} lines",
        _ => throw new InvalidDataException("Unknown slot kind.")
    };

    private sealed class Execution(DataGraph graph, Func<int,object?,object?,object> evaluate,
        Func<string,CancellationToken,Task<string>>? read, Action<DataEvent>? observe, DemandMode mode, List<DataExplanation>? explanations)
    {
        private readonly State[] states = new State[graph.Nodes.Length + 1];
        private readonly object?[] slots = new object?[graph.Nodes.Length + 1];
        private readonly bool[] needed = new bool[graph.Nodes.Length + 1];
        private readonly bool[] definite = new bool[graph.Nodes.Length + 1];
        private readonly bool[] retain = new bool[graph.Nodes.Length + 1];
        // Keep decisions in inspect mode only. The slot table can release the
        // predicate before the last excluded node is reported as skipped.
        private readonly bool[]? nonzero = explanations == null ? null : new bool[graph.Nodes.Length + 1];
        private readonly SortedDictionary<int,Pending> active = [];
        private readonly List<DataEvent> history = [];
        private ExceptionDispatchInfo? observerError;
        private int live, peak;
        private string? published;

        private void Send(string kind, int id, string? preview = null, string? error = null)
        {
            var item = new DataEvent(history.Count, kind, id, preview, error, live);
            history.Add(item);
            if (explanations != null)
            {
                var node = id == 0 || kind is "publish" or "drain" ? null : graph.Nodes[id - 1];
                int? arm = node?.Op == "Select" && states[node.Inputs[0]] == State.Ok
                    ? node.Inputs[nonzero![node.Inputs[0]] ? 1 : 2] : null;
                bool excluded = node != null && node.Guards.Any(g =>
                    states[Math.Abs(g)] == State.Ok && nonzero![Math.Abs(g)] != (g > 0));
                explanations.Add(DataExplanation.Capture(item, node, mode, definite[id], arm, excluded));
            }
            if (observerError != null) return;
            try { observe?.Invoke(item); }
            catch (Exception e) { observerError = ExceptionDispatchInfo.Capture(e); }
        }

        private void Finish(int id, State state, string? error = null)
        {
            states[id] = state;
            Send(state.ToString().ToLowerInvariant(), id, error: error);
        }

        private void Store(int id, object value)
        {
            states[id] = State.Ok;
            slots[id] = value;
            if (nonzero != null && value is int n) nonzero[id] = n != 0;
            peak = Math.Max(peak, ++live);
            Send(id == 0 ? "input" : "ok", id, Preview(value));
        }

        private bool True(int id) => (int)slots[id]! != 0;
        private int Chosen(DataNode node) => node.Inputs[True(node.Inputs[0]) ? 1 : 2];

        // Recompute over the bounded DAG, from consumers towards producers. A possible
        // branch keeps its producer alive until a predicate rules that branch out.
        private void Demand()
        {
            // Eager roots are obligations to settle, not consumers of stored values.
            // They survive publication, while branch guards still control admission.
            Array.Fill(needed, mode == DemandMode.Eager);
            Array.Clear(retain);
            Array.Fill(definite, mode == DemandMode.Eager);
            if (published == null) NeedValue(graph.Result, true);
            for (int i = graph.Nodes.Length; i > 0; --i)
            {
                if (!needed[i] || states[i] != State.Waiting) continue;
                var node = graph.Nodes[i - 1];
                bool enabled = true, required = definite[i];
                foreach (int guard in node.Guards)
                {
                    int id = Math.Abs(guard);
                    NeedValue(id, required);
                    if (states[id] is State.Waiting or State.Active)
                    {
                        required = false;
                        continue;
                    }
                    if (states[id] != State.Ok || True(id) != (guard > 0))
                    {
                        enabled = false;
                        break;
                    }
                }
                if (!enabled) continue;
                foreach (int prior in node.After)
                {
                    needed[prior] = true;
                    definite[prior] |= required;
                }
                if (node.Op == "Select")
                {
                    int predicate = node.Inputs[0];
                    NeedValue(predicate, required);
                    if (states[predicate] == State.Ok) NeedValue(Chosen(node), required);
                    else if (states[predicate] is State.Waiting or State.Active)
                    {
                        NeedValue(node.Inputs[1], false);
                        NeedValue(node.Inputs[2], false);
                    }
                }
                else foreach (int operand in node.Inputs) NeedValue(operand, required);
            }
            for (int i = 0; i < slots.Length; ++i)
                if (slots[i] != null && !retain[i]) { slots[i] = null; --live; }

            void NeedValue(int id, bool required)
            {
                needed[id] = retain[id] = true;
                definite[id] |= required;
            }
        }

        // In Prefetch mode possible demand is enough to start an isolated, cancelable provider and
        // total operations. A conversion, division or size check can fail. Its
        // observable outcome must never depend on which read finished first.
        private static bool MayStartEarly(string op) => op is
            "ReadText" or "Const" or "Copy" or "Select" or "Less" or "Add" or "Sub" or "Mul" or
            "Length" or "ByteCount" or "Count" or "FormatInt" or "Trim" or "TrimLines" or
            "Distinct" or "NonEmpty" or "Reverse" or "Sort";

        private Admission Ready(DataNode node)
        {
            foreach (int guard in node.Guards)
            {
                int id = Math.Abs(guard);
                if (states[id] is State.Waiting or State.Active) return Admission.Wait;
                if (states[id] != State.Ok) return Admission.Block;
                if (True(id) != (guard > 0)) return Admission.Skip;
            }
            bool waiting = false;
            foreach (int prior in node.After)
            {
                if (states[prior] is State.Waiting or State.Active) waiting = true;
                else if (states[prior] is not (State.Ok or State.Skipped)) return Admission.Block;
            }
            if (node.Op == "Select")
            {
                int predicate = node.Inputs[0];
                if (states[predicate] is State.Waiting or State.Active) return Admission.Wait;
                if (states[predicate] != State.Ok) return Admission.Block;
                return Operand(Chosen(node));
            }
            foreach (int operand in node.Inputs)
            {
                if (Operand(operand) == Admission.Block) return Admission.Block;
            }
            return waiting ? Admission.Wait : Admission.Ready;

            Admission Operand(int id)
            {
                if (states[id] is State.Waiting or State.Active) waiting = true;
                else if (states[id] != State.Ok) return Admission.Block;
                return waiting ? Admission.Wait : Admission.Ready;
            }
        }

        private void Start(DataNode node)
        {
            int id = node.Id;
            Send("start", id);
            if (node.Op == "ReadText")
            {
                states[id] = State.Active;
                active.Add(id, new Pending(read, node.Resource!));
                return;
            }
            object? Input(int n) => n < node.Inputs.Length ? slots[node.Inputs[n]] : null;
            try
            {
                var result = node.Op == "Select" ? slots[Chosen(node)]! : evaluate(id, Input(0), Input(1));
                Store(id, result);
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException or ArithmeticException or FormatException)
            {
                Finish(id, State.Failed, Clip(e.Message));
            }
        }

        private void Settle(int id, Pending pending)
        {
            active.Remove(id);
            using var stop = pending.Stop;
            var errors = new List<string>();
            var work = pending.Work;
            if (work.Exception is { } failure)
                errors.AddRange(failure.Flatten().InnerExceptions.Select(e => e.Message));
            if (pending.Callbacks?.Exception is { } cleanup)
                errors.AddRange(cleanup.Flatten().InnerExceptions.Select(e => e.Message));
            if (errors.Count > 0)
                Finish(id, State.Failed, Clip(string.Join(" | ", errors)));
            else if (work.IsCanceled)
            {
                // A concurrent deadline or unrelated token cannot acknowledge our request.
                try { work.GetAwaiter().GetResult(); }
                catch (OperationCanceledException e)
                {
                    if (stop.IsCancellationRequested && e.CancellationToken == stop.Token)
                        Finish(id, State.Canceled);
                    else Finish(id, State.Failed, "Provider canceled independently of the requested stop.");
                }
            }
            else
            {
                string value = work.GetAwaiter().GetResult();
                try { TextLibrary.Validate(value); Store(id, value); }
                catch (InvalidDataException e) { Finish(id, State.Failed, Clip(e.Message)); }
            }
        }

        private bool Advance()
        {
            Demand();
            if (published == null && states[graph.Result] == State.Ok)
            {
                published = (string)slots[graph.Result]!;
                Send("publish", graph.Result, Preview(published));
                return true;
            }

            DataNode? next = null;
            foreach (var node in graph.Nodes)
            {
                if (!needed[node.Id] || states[node.Id] != State.Waiting) continue;
                var admission = Ready(node);
                if (admission == Admission.Wait) continue;
                if (admission is Admission.Skip or Admission.Block)
                {
                    Finish(node.Id, admission == Admission.Skip ? State.Skipped : State.Blocked);
                    return true;
                }
                if (!definite[node.Id] && (mode != DemandMode.Prefetch || !MayStartEarly(node.Op)))
                    continue;
                if (node.Op == "ReadText") { Start(node); return true; }
                next ??= node;
            }
            if (next != null) { Start(next); return true; }

            // Let synchronous decisions and publication finish before signaling a
            // provider. Never infer provider settlement from a cancellation request.
            foreach (var (id, pending) in active)
            {
                if (needed[id] || pending.Work.IsCompleted || pending.Callbacks != null) continue;
                Send("cancel-request", id);
                pending.Cancel();
            }
            for (int i = 1; i < states.Length; i++)
                if (!needed[i] && states[i] == State.Waiting) Finish(i, State.Skipped);
            foreach (var (id, pending) in active)
            {
                if (!pending.Complete) continue;
                Settle(id, pending);
                return true;
            }
            return false;
        }

        public async Task<DataReport> Run(string source)
        {
            Store(0, source);
            source = string.Empty;
            try
            {
                while (true)
                {
                    if (Advance()) continue;
                    if (active.Count == 0) break;
                    await Task.WhenAny(active.Values.Select(p => p.Next)).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (var p in active.Values) if (!p.Work.IsCompleted) p.Cancel();
                foreach (var p in active.Values)
                {
                    await Task.WhenAll(p.Work, p.Callbacks ?? Task.CompletedTask)
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    p.Stop.Dispose();
                }
            }
            if (states.Contains(State.Waiting)) throw new InvalidDataException("Unresolved graph dependency.");
            Send("drain", graph.Result);
            observerError?.Throw();
            return new(published, published != null && !states.Contains(State.Failed), [.. history], peak);
        }
    }
}
