// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Monad.MapExecution;
using static Monad.Compiler.SafetyIntervals;

namespace Monad.Compiler;

/// <summary>One local condition on successfully demanded operands. Arithmetic
/// conditions use mathematical integers and are explanations, not Give code.</summary>
public enum CallObligation
{
    NonzeroDivisor,
    AvoidSignedDivisionOverflow,
    SumFitsInt32,
    DifferenceFitsInt32,
    EntryRequirement,
    CalleeRequirement,
    Postcondition,
    ExplicitRequire
}

/// <summary>A decision from a demanded method case, including lazy consumers
/// and strict siblings. Follow Occurrence from the partition root, using
/// each caller slot and child case. Context is neither a trace nor a list of preconditions.</summary>
public sealed record CallDecision(int Case, ImmutableArray<CallUse> Occurrence, CallCheck Check);

/// <summary>Partition indexes Actual.Cover and its checked witness. Path ends
/// at the operation that introduced the escaping failure. The condition
/// addresses this hazard only, even when another hazard shares the site.</summary>
public sealed record CallSuggestion(int Partition, ImmutableArray<CallSourceSite> Path,
    CallObligation Obligation, string Condition, CallCheck Operation, ImmutableArray<CallDecision> Context)
{
    /// <summary>A failed callee precondition belongs at this calling occurrence.
    /// Path ends at the rejected requirement. No body check is inferred from rejection.</summary>
    public CallSourceSite? RejectedCall =>
        Obligation == CallObligation.CalleeRequirement && Path is [_, _, ..] ? Path[^2] : null;
}

/// <summary>Union of the indicated successful boxes of Actual.Cover, in input
/// order. Never take a coordinate-wise hull. These are sufficient inputs
/// for success. Any contract edit requires explicit opt-in and caller rechecking.</summary>
public sealed record CallCandidate(ImmutableArray<int> SuccessfulPartitions)
{
    public bool RequiresExplicitOptIn => true;
}

/// <summary>Actual covers the complete exported input types, including rejected
/// calls. Candidate is present only for a mix of successes and failures. It
/// does not affect Actual, binding, execution or other analyses.</summary>
public sealed record CallAdvice(ImmutableArray<string> InputTypes, CallSafetyReport Actual,
    ImmutableArray<CallSuggestion> Suggestions, CallCandidate? Candidate);

/// <summary>Discard on any edit. Retrieve evidence only with the current immutable build.</summary>
public sealed class CallAdviceReport
{
    private readonly WeakReference<GivePackage> snapshot;
    private readonly CallAdvice? advice;
    public int Budget { get; }
    public SafetyVerdict Verdict => advice?.Actual.Verdict ?? SafetyVerdict.Unknown;
    public string? UnknownReason { get; }

    internal CallAdviceReport(GivePackage package, int budget, CallAdvice? value, string? reason)
    {
        snapshot = new(package);
        Budget = budget;
        advice = value;
        UnknownReason = reason;
    }

    public bool TryGetAdvice(GivePackage current, [NotNullWhen(true)] out CallAdvice? value)
    {
        value = snapshot.TryGetTarget(out var original) && ReferenceEquals(current, original) ? advice : null;
        return value != null;
    }
}

public static partial class GiveCallSafety
{
    /// <summary>Analyze an exported entry on all inputs. Up to sixteen int or
    /// bool arguments. A single budget (0..500000) covers analysis, checked
    /// replay, source mapping and advice. Unknown publishes no partial evidence.</summary>
    public static CallAdviceReport AdviseSource(GivePackage snapshot, string entry, int budget = 50000)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        try
        {
            if (budget is < 0 or > 500000) throw new Unknown("Invalid analysis budget.");
            var model = snapshot.Model;
            var root = model.Analyze(entry);
            if (root.Inputs.Length > 16 || root.Inputs.Any(type => type is not ("int" or "bool")))
                throw new Unknown("Expected at most 16 int or bool arguments.");
            return new(snapshot, budget, new Query(model, root, budget).Advise(snapshot), null);
        }
        catch (Exception e) when (e is InvalidDataException or Unknown)
        {
            return new(snapshot, budget, null, e.Message);
        }
    }

    private sealed partial class Query
    {
        public CallAdvice Advise(GivePackage snapshot)
        {
            Spend(1 + root.Inputs.Length);
            var source = Map(snapshot, [.. root.Inputs.Select(type => type == "bool"
                ? new SafetyRange(0, 1) : new SafetyRange(int.MinValue, int.MaxValue))]);
            var actual = source.Report;
            var successfulBoxes = ImmutableArray.CreateBuilder<int>();
            var suggestions = ImmutableArray.CreateBuilder<CallSuggestion>();
            for (int i = 0; i < actual.Cover.Length; i++)
            {
                Spend();
                var leaf = actual.Cover[i];
                var caller = actual.Cases[leaf.RootCase];
                if (leaf.Witness == null)
                {
                    if (caller.Result == null || caller.Fault != null) throw new Unknown("Missing successful result.");
                    successfulBoxes.Add(i);
                    continue;
                }
                if (!source.TryGetPath(snapshot, i, out var path) || path.IsEmpty ||
                    caller.Fault is not { } fault || fault.Failure != leaf.Witness.Failure)
                    throw new Unknown("Missing checked failure path.");
                var origin = actual.Cases[fault.Case];
                if (path[^1].Method != origin.Method || path[^1].Slot != fault.Slot)
                    throw new Unknown("Mismatched source origin.");
                Spend(origin.Checks.Length);
                var check = origin.Checks.FirstOrDefault(c => c.Slot == fault.Slot && c.Failure == fault.Failure)
                    ?? throw new Unknown("Missing introducing check.");
                var (kind, condition) = (check.Operation, fault.Failure) switch
                {
                    ("Div", ScalarFailure.DivisionByZero) => (CallObligation.NonzeroDivisor, "right != 0"),
                    ("Div", ScalarFailure.Overflow) => (CallObligation.AvoidSignedDivisionOverflow,
                        "left != -2147483648 || right != -1"),
                    ("Add", ScalarFailure.Overflow) => (CallObligation.SumFitsInt32, "-2147483648 <= left + right <= 2147483647"),
                    ("Sub", ScalarFailure.Overflow) => (CallObligation.DifferenceFitsInt32, "-2147483648 <= left - right <= 2147483647"),
                    ("Require", ScalarFailure.Contract) => Contract(path),
                    _ => throw new Unknown("Unsupported obligation.")
                };
                suggestions.Add(new(i, path, kind, condition, check, Decisions(leaf.RootCase)));
            }
            CallCandidate? candidate = successfulBoxes.Count > 0 && suggestions.Count > 0
                ? new(successfulBoxes.ToImmutable()) : null;
            return new(root.Inputs, actual, suggestions.ToImmutable(), candidate);

            (CallObligation, string) Contract(ImmutableArray<CallSourceSite> path)
            {
                // Map has already required a direct invocation or declaration
                // condition. Distinguish these on the same immutable syntax.
                var site = path[^1];
                foreach (var (unit, pinned, _) in snapshot.CallUnits())
                {
                    Spend();
                    if (pinned) continue;
                    foreach (var file in unit.Files)
                    {
                        Spend();
                        if (!ReferenceEquals(file.Source, site.Source)) continue;
                        foreach (var fn in file.Root.Functions)
                        {
                            Spend();
                            if (unit.Name + "." + fn.Name.Text != site.Method) continue;
                            if (fn.Requires?.Span == site.Span)
                                return path.Length == 1
                                    ? (CallObligation.EntryRequirement, "entry requirement must hold")
                                    : (CallObligation.CalleeRequirement, "actual arguments must satisfy the callee requirement");
                            if (fn.Ensures?.Span == site.Span)
                                return (CallObligation.Postcondition, "result must satisfy the declared postcondition");
                            return (CallObligation.ExplicitRequire, "Require predicate must hold");
                        }
                    }
                }
                throw new Unknown("Missing contract owner.");
            }

            ImmutableArray<CallDecision> Decisions(int start)
            {
                // Ownership paths omit lazy consumers. Follow demanded calls
                // from this partition only. Shared cases can be reached by
                // different call slots. Charge every expanded occurrence.
                var context = ImmutableArray.CreateBuilder<CallDecision>();
                var pending = new Stack<(int Case, ImmutableArray<CallUse> Chain)>();
                pending.Push((start, []));
                while (pending.TryPop(out var item))
                {
                    var frame = actual.Cases[item.Case];
                    Spend(1 + frame.Checks.Length + frame.Calls.Length);
                    foreach (var check in frame.Checks)
                    {
                        if (check.Outcome == null) continue;
                        Spend(item.Chain.Length);
                        context.Add(new(item.Case, item.Chain, check));
                    }
                    foreach (var use in frame.Calls)
                    {
                        Spend(1 + item.Chain.Length);
                        pending.Push((use.Case, item.Chain.Add(use)));
                    }
                }
                return context.ToImmutable();
            }
        }
    }
}
