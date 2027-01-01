// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Compiler.SafetyIntervals;

namespace Monad.Compiler;

/// <summary>Zero-based formal. Null bounds mean that the actual failed.</summary>
public sealed record ArgumentDemand(int Index, SafetyRange? Bounds);
/// <summary>One decision or arithmetic check at a local, one-based model slot.</summary>
public sealed record CallCheck(int Slot, string Operation, SafetyRange Left, SafetyRange? Right,
    bool? Outcome, ScalarFailure? Failure, int? Predicate = null);
/// <summary>Index of the case that justified this call occurrence in its caller.</summary>
public sealed record CallUse(int Slot, int Case);
/// <summary>Analytic origin. For each witnessed root, replay authenticates the
/// escaping fault and its full path. Secondary faults are predictions only.</summary>
public sealed record CallFault(int Case, int Slot, ScalarFailure Failure);

/// <summary>Successful results are conditional on the listed argument demands.
/// Requirements are checks in their own right, including at the public root.</summary>
public sealed record MethodCase(string Method, ImmutableArray<ArgumentDemand> Demands,
    ImmutableArray<CallCheck> Checks, ImmutableArray<CallUse> Calls, SafetyRange? Result, CallFault? Fault);
public sealed record CallWitness(ImmutableArray<int> Inputs, ScalarFailure Failure);
public sealed record CallPartition(ImmutableArray<SafetyRange> Box, int RootCase, CallWitness? Witness);
public sealed record CallSafetyReport(string Entry, ImmutableArray<SafetyRange> Domain, SafetyVerdict Verdict,
    ImmutableArray<CallPartition> Cover, ImmutableArray<MethodCase> Cases, string? UnknownReason);

/// <summary>Advisory evidence over a requested verified entry and its pure dependencies.
/// No analysis state is shared with execution, other packages or later queries.</summary>
public static partial class GiveCallSafety
{
    public static CallSafetyReport Analyze(EntryPackage package, string entry,
        ImmutableArray<SafetyRange> domain, int budget = 50000)
    {
        ArgumentNullException.ThrowIfNull(package);
        try
        {
            if (budget is < 0 or > 500000) throw new Unknown("Invalid analysis budget.");
            return new Query(package, package.Analyze(entry), budget).Check(domain);
        }
        catch (Exception e) when (e is InvalidDataException or Unknown)
        {
            return new(entry, domain, SafetyVerdict.Unknown, [], [], e.Message);
        }
    }

    private readonly record struct Result(Value? Number, CallFault? Fault = null)
    {
        public Value Required => Number ?? throw new Unknown("Missing value after settlement.");
    }

    private sealed partial class Query(EntryPackage package, EntrySummary root, int budget)
    {
        private readonly Dictionary<string, EntrySummary> bodies = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> costs = new(StringComparer.Ordinal);
        private readonly List<MethodCase> cases = [];
        private readonly List<int> replayCosts = [];
        private readonly Dictionary<string, List<int>> successful = new(StringComparer.Ordinal);
        private EntryRunner? runner;
        private int depth;

        private void Spend(int n = 1)
        {
            if (budget < n) throw new Unknown("Analysis budget exhausted.");
            budget -= n;
        }

        public CallSafetyReport Check(ImmutableArray<SafetyRange> domain)
        {
            if (package.Library != null || domain.IsDefault || domain.Length != root.Inputs.Length || domain.Length > 16)
                throw new Unknown("Expected a closed entry and up to 16 explicit argument ranges.");
            for (int i = 0; i < domain.Length; i++)
                if (domain[i].Low > domain[i].High ||
                    root.Inputs[i] == "bool" && (domain[i].Low < 0 || domain[i].High > 1))
                    throw new Unknown($"Invalid domain at input {i}.");

            foreach (var body in root.Dependencies.Append(root))
            {
                if (body.Plan.Roots is not [var slot] || slot != body.Plan.Result)
                    throw new Unknown("Expected one result root per method.");
                int cost = 0;
                foreach (var step in body.Plan.Steps)
                {
                    var a = step.Activity;
                    int work = 1 + a.Inputs.Length + a.Guards.Length + a.After.Length;
                    Spend(work);
                    cost += work;
                    if (a.Type is not ("int" or "bool") || a.Effect != Effect.Pure ||
                        step.Previous != null || !step.Predecessors.IsDefault ||
                        !(a.Name is "Parameter" or "Const" or "Copy" or "Truth" or "Flag" or "Not"
                            or "Select" or "Require" or "Same" or "Different" or "Less" or "AtMost" or "Greater"
                            or "AtLeast" or "Add" or "Sub" or "Div" || a.Name.StartsWith("call.", StringComparison.Ordinal)))
                        throw new Unknown($"Unsupported {body.Name} %{a.Id} {a.Name}.");
                }
                bodies.Add(body.Name, body);
                costs.Add(body.Name, cost);
                successful.Add(body.Name, []);
            }

            var pending = new Stack<ImmutableArray<SafetyRange>>();
            var cover = ImmutableArray.CreateBuilder<CallPartition>();
            pending.Push(domain);
            while (pending.TryPop(out var box))
            {
                int start = cases.Count;
                try
                {
                    int id = Invoke(root, i => new(new Value(box[i].Low, box[i].High, i)));
                    var witness = cases[id].Fault is { } f ? Replay(box, id, f) : null;
                    cover.Add(new(box, id, witness));
                }
                catch (Split cut)
                {
                    // A split abandons the partial derivation, including nested memo entries.
                    for (int i = cases.Count - 1; i >= start; i--)
                        if (cases[i] is { Result: not null } solved)
                        {
                            var ids = successful[solved.Method];
                            ids.RemoveAt(ids.Count - 1);
                        }
                    cases.RemoveRange(start, cases.Count - start);
                    replayCosts.RemoveRange(start, replayCosts.Count - start);
                    Spend(3 * box.Length);
                    Partition(pending, box, cut);
                }
            }
            var verdict = cover.Any(p => p.Witness != null) ? SafetyVerdict.Witness : SafetyVerdict.Proved;
            return new(root.Name, domain, verdict, cover.ToImmutable(), [.. cases], null);
        }

        private CallWitness Replay(ImmutableArray<SafetyRange> box, int id, CallFault prediction)
        {
            // Reserve the expanded work of this leaf, including every reused invocation.
            Spend(replayCosts[id] + box.Length);
            runner ??= new EntryRunner(package.Link([root.Name], [])[root.Name],
                (_, _) => throw new Unknown("Unexpected provider."));
            ImmutableArray<int> point = [.. box.Select(r => r.Low)];
            object[] args = [.. point.Select((x, i) => root.Inputs[i] == "bool" ? (object)(x == 1) : x)];
            EntryFailureEvidence? observed;
            try { observed = runner.CheckFailure(args, new(new(replayCosts[id], 0, 0))); }
            catch (Exception e) when (e is CheckedWorkLimitException or NotSupportedException)
            {
                throw new Unknown("Checked failure evidence unavailable.");
            }
            if (observed == null || observed.Failure != prediction.Failure || !Matches(observed.Path))
                throw new Unknown("Checked replay disagreed with the predicted failure or call path.");
            checkedPaths?.Add(id, observed.Path);
            return new(point, observed.Failure);

            bool Matches(ImmutableArray<EntryFaultSite> path)
            {
                int owner = id;
                for (int i = 0; i < path.Length; i++)
                {
                    var site = path[i];
                    var frame = cases[owner];
                    if (frame.Method != site.Method || frame.Fault != prediction) return false;
                    if (i == path.Length - 1)
                        return owner == prediction.Case && site.Slot == prediction.Slot &&
                            frame.Checks.Any(c => c.Slot == site.Slot && c.Failure == observed.Failure);
                    var call = frame.Calls.FirstOrDefault(c => c.Slot == site.Slot);
                    if (call == null) return false;
                    owner = call.Case;
                }
                return false;
            }
        }

        private int Invoke(EntrySummary body, Func<int, Result> argument)
        {
            // Conditions are ordered first reads. A matching prefix implies that
            // the next formal really is demanded. Stop on the first mismatch.
            // Aliases between different formals never participate in a proof.
            var candidates = successful[body.Name];
            // An argument can itself call this method, growing the list.
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                int index = candidates[i];
                Spend(1 + cases[index].Demands.Length);
                if (cases[index].Demands.All(d => argument(d.Index).Number?.Bounds == d.Bounds))
                    return index;
            }

            var plan = body.Plan;
            Spend(plan.Steps.Length + 1);
            int id = cases.Count;
            cases.Add(null!); // Reserve the occurrence before a child can refer to its caller's fault.
            replayCosts.Add(costs[body.Name]);
            var values = new Result?[plan.Steps.Length + 1];
            var demands = ImmutableArray.CreateBuilder<ArgumentDemand>();
            var checks = ImmutableArray.CreateBuilder<CallCheck>();
            var calls = ImmutableArray.CreateBuilder<CallUse>();
            Result result = Read(plan.Result);
            cases[id] = new(body.Name, demands.ToImmutable(), checks.ToImmutable(), calls.ToImmutable(),
                result.Number?.Bounds, result.Fault);
            if (result.Number != null) candidates.Add(id);
            return id;

            Result Read(int slot, bool completion = false)
            {
                Spend();
                if (++depth > 128) throw new Unknown("Demand depth exceeded.");
                try
                {
                    var r = values[slot] ??= Evaluate(plan.Steps[slot - 1].Activity);
                    if (!completion && r == default) throw new Unknown("Skipped value dependency.");
                    return r;
                }
                finally { depth--; }
            }

            Result Evaluate(Activity a)
            {
                var args = a.Inputs;
                Result Arg(int i) => Read(args[i]);
                foreach (int guard in a.Guards)
                {
                    var test = Read(Math.Abs(guard));
                    if (test.Fault != null) return test;
                    bool outcome = Truth(test.Required);
                    checks.Add(new(a.Id, "Guard", test.Required.Bounds, null, outcome, null, guard));
                    if (outcome != (guard > 0)) return default;
                }
                // The checked entry scheduler settles all strict siblings, even
                // after a fault. Keep the first failure in dependency order.
                CallFault? first = null;
                foreach (int prior in a.After)
                {
                    var edge = Read(prior, completion: true);
                    first ??= edge.Fault;
                }
                if (first != null) return new(null, first);
                if (a.Name == "Parameter")
                {
                    var input = argument(a.Id - 1);
                    demands.Add(new(a.Id - 1, input.Number?.Bounds));
                    return input;
                }
                if (a.Name == "Const") return new(Value.Point(a.Literal!.Value));
                if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                {
                    int child = Invoke(bodies[a.Name[5..]], Arg);
                    calls.Add(new(a.Id, child));
                    replayCosts[id] = Math.Min(500001, replayCosts[id] + replayCosts[child]);
                    var summary = cases[child];
                    return summary.Result is { } r ? new(new Value(r.Low, r.High)) : new(null, summary.Fault);
                }
                var left = Arg(0);
                if (a.Name is "Select" or "Require")
                {
                    if (left.Fault != null) return left;
                    bool yes = Truth(left.Required);
                    bool failed = !yes && a.Name == "Require";
                    checks.Add(new(a.Id, a.Name, left.Required.Bounds, null, yes,
                        failed ? ScalarFailure.Contract : null, args[0]));
                    if (failed) return new(null, new(id, a.Id, ScalarFailure.Contract));
                    return Arg(yes ? 1 : 2);
                }
                if (args.Length == 1)
                {
                    if (left.Fault != null || a.Name is "Copy" or "Flag") return left;
                    return new(Bit(Truth(left.Required) != (a.Name == "Not")));
                }
                var right = Arg(1);
                if (left.Fault != null) return left;
                if (right.Fault != null) return right;
                var x = left.Required;
                var y = right.Required;
                try
                {
                    var value = Binary(a, x, y, useInputAliases: false);
                    if (a.Name is "Div" or "Add" or "Sub")
                        checks.Add(new(a.Id, a.Name, x.Bounds, y.Bounds, null, null));
                    return new(value);
                }
                catch (Fault error)
                {
                    checks.Add(new(a.Id, a.Name, x.Bounds, y.Bounds, null, error.Failure));
                    return new(null, new(id, a.Id, error.Failure));
                }
            }
        }
    }
}
