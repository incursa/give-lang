// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>One-based slot in the named, verified method.</summary>
public readonly record struct EntryFaultSite(string Method, int Slot);

/// <summary>Outer call occurrences followed by the operation that introduced
/// the escaped failure. An argument keeps its producing frame.</summary>
public sealed record EntryFailureEvidence(ScalarFailure Failure, ImmutableArray<EntryFaultSite> Path);

public sealed partial class EntryRunner
{
    // Only the explicit query accesses this flag. The revalidated closure of
    // this runner is immutable. Never cache evidence or invocation state.
    private volatile bool evidenceSupported;

    /// <summary>Run the closed checked integer/Boolean fragment. Return null on
    /// success. Unsupported programs, invalid arguments, policy limits and
    /// cancellation throw normally. No output values or provider calls.</summary>
    public EntryFailureEvidence? CheckFailure(object[] args, CheckedWorkMeter meter, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        token.ThrowIfCancellationRequested();
        if (!evidenceSupported)
        {
            if (library != null || !bindings.IsEmpty || !entry.Requirements.IsEmpty ||
                !entry.Dependencies.Append(entry).All(Supported))
                throw new NotSupportedException("Expected a closed pure integer/Boolean entry for checked failure evidence.");
            evidenceSupported = true;
        }
        var log = new FailureLog();
        try { RunCheckedCore(args, token, null, meter, log); }
        catch (Exception error) when (log.Selected is { } selected && ReferenceEquals(error, selected.Error))
        {
            return selected.Origin.Path(selected.Kind);
        }
        return null;

        bool Supported(EntrySummary body)
        {
            token.ThrowIfCancellationRequested();
            if (body.Plan.Roots is not [var root] || root != body.Plan.Result) return false;
            foreach (var step in body.Plan.Steps)
            {
                var a = step.Activity;
                if (a.Type is not ("int" or "bool") || a.Effect != Effect.Pure ||
                    step.Previous != null || !step.Predecessors.IsDefault ||
                    !(a.Name is "Parameter" or "Const" or "Copy" or "Truth" or "Flag" or "Not" or
                        "Select" or "Require" or "Same" or "Different" or "Less" or "AtMost" or "Greater"
                        or "AtLeast" or "Add" or "Sub" or "Div" || a.Name.StartsWith("call.", StringComparison.Ordinal)))
                    return false;
            }
            return true;
        }
    }

    private sealed class EvidenceCell(FailureLog log, EvidenceCell? caller, string method, int slot) : Cell
    {
        public FailureLog Log => log;
        public EvidenceCell? Caller => caller;
        public EntryFaultSite Site => new(method, slot);

        public EntryFailureEvidence Path(ScalarFailure kind)
        {
            var chain = new Stack<EntryFaultSite>();
            for (EvidenceCell? owner = this; owner != null; owner = owner.Caller)
                chain.Push(owner.Site);
            return new(kind, [.. chain]);
        }
    }

    private sealed class FailureLog
    {
        internal sealed record Capture(EvidenceCell Origin, Exception Error, ScalarFailure Kind);
        private readonly Dictionary<Failure, Capture> origins = new(ReferenceEqualityComparer.Instance);
        public Capture? Selected { get; private set; }

        public void Record(EvidenceCell cell, Exception error)
        {
            if (cell.ValueOrigin && ScalarRunner.Classify(error) is { } kind)
                origins.Add(cell.Fault!, new(cell, error, kind));
        }

        // In this fragment every failure is a value failure. Joins preserve
        // the exact first Failure object. Never choose by exception type,
        // lexical order or the last strict sibling to settle.
        public void Select(Failure escaped) => Selected = origins.GetValueOrDefault(escaped);
    }
}
