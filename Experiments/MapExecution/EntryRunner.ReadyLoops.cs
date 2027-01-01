// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>One request's opt-in loop worker ceiling (including the caller)
/// and counters. Read counters after awaiting the request. Never share or reuse.</summary>
public sealed class ReadyLoops
{
    private readonly Action<int, IterationEvent>? visit;
    public ReadyLoops(int workers)
    {
        if (workers is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(workers));
        Workers = workers;
    }

    // Test rendezvous only, separate from user iteration observation.
    internal ReadyLoops(int workers, Action<int, IterationEvent> visit) : this(workers) => this.visit = visit;

    public int Workers { get; }
    public int Candidates { get; internal set; }
    public int Demands { get; internal set; }
    public int Starts { get; private set; }
    public int Hits { get; internal set; }
    public int Peak { get; private set; }
    public int StartsWhilePending { get; private set; }
    private readonly object gate = new();
    private int running, used;
    internal void Begin()
    {
        if (Interlocked.Exchange(ref used, 1) != 0) throw new InvalidOperationException("Use fresh loop evidence.");
    }

    internal IterationOptions? Options(int slot) =>
        visit == null ? null : new(observe: e => visit(slot, e));

    internal void Enter(bool pending)
    {
        lock (gate)
        {
            Starts++;
            if (pending) StartsWhilePending++;
            Peak = Math.Max(Peak, ++running);
        }
    }

    internal void Exit() { lock (gate) running--; }
}

public sealed partial class EntryRunner
{
    private sealed record LoopCall(int Slot, string Method, int Input);
    private readonly record struct Answer(object? Value, Exception? Error);

    // Private to one invocation. Only the driver mutates the cache and queues.
    // Each worker gets a fresh evaluator frame. It receives no provider, no
    // parent cell and no shared mutable cursor, quota or proof specialization.
    private sealed class ReadyPlan
    {
        private readonly ReadyLoops evidence;
        private readonly Dictionary<int, LoopCall> sites = [];
        private readonly Dictionary<string, EntryRunner> runners = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, int), object> successes = [];
        private readonly object[] inputs;
        private readonly bool reference;
        internal object? Root;
        private const int Limit = 32;
        private readonly Dictionary<int, Answer> outcomes = [];
        private readonly Dictionary<int, LoopCall> required = [];
        private readonly HashSet<int> parkable = [];

        internal ReadyPlan(EntryRunner runner, ReadyLoops evidence, object[] inputs, bool reference)
        {
            this.evidence = evidence;
            this.inputs = inputs;
            this.reference = reference;
            var root = runner.entry;
            // An argument slot denotes a specific request snapshot, even if
            // another slot contains identical bytes. Never force a lazy edge
            // to make a cache key. Reject the full transitive host closure.
            foreach (var step in root.Plan.Steps)
            {
                var a = step.Activity;
                if (sites.Count == Limit) break;
                if (a.Form != Form.Apply || a.Effect != Effect.Pure || a.Type != "int" ||
                    !a.Name.StartsWith("call.", StringComparison.Ordinal) ||
                    a.Inputs is not [int input] || input > root.Inputs.Length ||
                    root.Plan.Steps[input - 1].Activity.Form != Form.Argument ||
                    root.Inputs[input - 1] is not ("bytes" or "int" or "text")) continue;
                string name = a.Name[5..];
                if (!runners.ContainsKey(name))
                {
                    var callee = root.Dependencies.Single(d => d.Name == name);
                    // A helper can reach a loop through a library. Schedule the
                    // whole call so its own guards still decide whether to iterate.
                    if (!callee.Requirements.IsEmpty || !callee.ReachesIteration) continue;
                    // Use the same verified registry, including private dependencies.
                    runners.Add(name, new EntryRunner((runner.definitions, callee, null), null, 0, null, null));
                }
                sites.Add(a.Id, new(a.Id, name, input));
            }
            evidence.Candidates = sites.Count;
            if (sites.Count == 0) return;

            // A strict unguarded join demands every input even if an earlier
            // sibling fails. Never descend past a lazy edge, guard, After or
            // receiver predecessor. No speculative calls into provider code.
            var plan = root.Plan;
            var stack = new Stack<int>(plan.Roots);
            var seen = new HashSet<int>();
            while (stack.TryPop(out int id))
            {
                if (!seen.Add(id)) continue;
                var step = plan.Steps[id - 1];
                var a = step.Activity;
                if (step.Previous != null || !step.Predecessors.IsDefaultOrEmpty ||
                    !a.After.IsEmpty || !a.Guards.IsEmpty || a.Form != Form.Apply) continue;
                if (sites.TryGetValue(id, out var site)) required.Add(id, site);
                if (!Arithmetic(a) && !a.Name.StartsWith("host.", StringComparison.Ordinal)) continue;
                foreach (int input in a.Inputs) stack.Push(input);
            }
            if (required.Count != 0) FindTerminalInputs(plan);
        }

        private static bool Arithmetic(Activity a) => a.Form == Form.Apply &&
            a.Name is "Add" or "Sub" or "Mul" or "Div" or "Copy";

        // Delay pure amounts to expose sibling lookups, never a call that
        // could enable one provider before another. First require all roots
        // to reach only one plain receiver chain through strict arithmetic.
        // Thus, until its first write, the only possible callbacks are in
        // that write's input graph. Every later write waits on its predecessor.
        private void FindTerminalInputs(Plan plan)
        {
            string? resource = null;
            var stack = new Stack<int>(plan.Roots);
            var seen = new HashSet<int>();
            while (stack.TryPop(out int id))
            {
                if (!seen.Add(id)) continue;
                var step = plan.Steps[id - 1];
                var a = step.Activity;
                if (!a.Guards.IsEmpty || !a.After.IsEmpty || !step.Predecessors.IsDefaultOrEmpty) return;
                if (a.Effect == Effect.Ordered && a.Groups.IsDefault)
                {
                    resource ??= a.Resource;
                    if (a.Resource != resource) return;
                    if (step.Previous is int prior) stack.Push(prior);
                }
                else if (Arithmetic(a))
                    foreach (int input in a.Inputs) stack.Push(input);
                else if (a.Form is not (Form.Argument or Form.Constant)) return;
            }
            if (resource == null) return;

            // In reverse topological order, exclude any site with even one
            // path to a predicate, call, other host or non-arithmetic use.
            var blocked = new bool[plan.Steps.Length + 1];
            foreach (int root in plan.Roots) blocked[root] = true;
            for (int i = plan.Steps.Length - 1; i >= 0; i--)
            {
                var step = plan.Steps[i];
                var a = step.Activity;
                foreach (int guard in a.Guards) blocked[Math.Abs(guard)] = true;
                foreach (int prior in a.After) blocked[prior] = true;
                if (step.Previous is int previous) blocked[previous] = true;
                if (!step.Predecessors.IsDefault)
                    foreach (int prior in step.Predecessors) blocked[prior] = true;
                if (!blocked[a.Id] && required.ContainsKey(a.Id)) parkable.Add(a.Id);
                if (a.Effect == Effect.Ordered && a.Resource == resource && a.Groups.IsDefault) continue;
                if (!blocked[a.Id] && Arithmetic(a) && a.Guards.IsEmpty && a.After.IsEmpty) continue;
                foreach (int input in a.Inputs) blocked[input] = true;
            }
        }

        // Reached only after the original guard, order and After edges.
        internal LoopCall? Demand(object frame, int slot)
        {
            if (!ReferenceEquals(Root, frame) || !sites.TryGetValue(slot, out var call)) return null;
            return call;
        }

        internal bool CanPark(LoopCall call) => parkable.Contains(call.Slot) && !outcomes.ContainsKey(call.Slot);

        internal void Fill(Func<bool> pending, CancellationToken token)
        {
            if (required.Count == 0) return;
            var calls = required.Values.ToArray();
            required.Clear();
            var answers = Evaluate(calls, pending, token);
            for (int i = 0; i < calls.Length; i++) outcomes.Add(calls[i].Slot, answers[i]);
        }

        internal Answer Take(LoopCall call, Func<bool> pending, CancellationToken token)
        {
            if (outcomes.Remove(call.Slot, out var result)) return result;
            required.Remove(call.Slot);
            return Evaluate([call], pending, token)[0];
        }

        private Answer[] Evaluate(LoopCall[] calls, Func<bool> pending, CancellationToken token)
        {
            evidence.Demands += calls.Length;
            var results = new Answer[calls.Length];
            var groups = Enumerable.Range(0, calls.Length)
                .GroupBy(i => (calls[i].Method, calls[i].Input)).ToArray();
            var fresh = groups.Where(group => !successes.ContainsKey(group.Key)).ToArray();

            Answer Run(LoopCall call)
            {
                token.ThrowIfCancellationRequested();
                var child = runners[call.Method];
                var options = evidence.Options(call.Slot);
                object[] args = [inputs[call.Input - 1]];
                evidence.Enter(pending());
                try
                {
                    return new(reference ? child.RunChecked(args, token, options) :
                        child.Run(args, token, options), null);
                }
                catch (Exception e) when (ScalarRunner.Classify(e) != null && !token.IsCancellationRequested)
                {
                    // Return faults to their original call sites. Neither
                    // completion order nor a failed sibling chooses the error.
                    return new(null, e);
                }
                finally { evidence.Exit(); }
            }

            var answers = CollectionExecution.Map(fresh, group => Run(calls[group.First()]), evidence.Workers, token);
            for (int i = 0; i < fresh.Length; i++)
            {
                results[fresh[i].First()] = answers[i];
                if (answers[i].Value is { } value) successes.Add(fresh[i].Key, value);
            }
            foreach (var group in groups)
            foreach (int i in group)
            {
                if (results[i] != default) continue;
                if (successes.TryGetValue(group.Key, out var value))
                {
                    evidence.Hits++;
                    results[i] = new(value, null);
                }
                else results[i] = Run(calls[i]); // Failures are never memoized.
            }
            return results;
        }
    }
}
