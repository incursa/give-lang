// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Computation;

// Limit specialization independently of execution. Once exhausted, later
// operations get full-width intervals and retain all their checks.
internal sealed class ProofBudget
{
    private int slots;
    internal ProofBudget(int slots = 65536)
    {
        if (slots is < 0 or > 1048576) throw new ArgumentOutOfRangeException(nameof(slots));
        this.slots = slots;
    }
    private int folds = 8;
    public bool Exhausted => slots == 0;
    public bool Admit(Plan body, bool fold = false)
    {
        if (body.Steps.Length > slots || fold && folds == 0) return false;
        slots -= body.Steps.Length;
        if (fold) folds--;
        return true;
    }
}

/// <summary>One proof per occurrence, even when an entry uses a part twice.
/// Null stages use checked execution. Record facts follow the validated layout.</summary>
public sealed class CompositionProof
{
    public ImmutableArray<ScalarProof?> Stages { get; }
    internal ScalarProof.Value Output { get; }

    internal CompositionProof(ScalarComposition app, string entry, ScalarProof.Value[] inputs, ProofBudget budget)
    {
        var stages = ImmutableArray.CreateBuilder<ScalarProof?>();
        foreach (var name in app.Entry(entry).Calls)
        {
            var part = app.Parts[name];
            var proof = budget.Admit(part.Body, !part.Functions.IsEmpty)
                ? new ScalarProof(part.Body, part, inputs, null) : null;
            stages.Add(proof);
            Output = proof?.Output ?? new(ScalarProof.Full(part.Output));
            inputs = [Output];
        }
        Stages = stages.ToImmutable();
    }
}

/// <summary>Context-sensitive decisions for one entry. Call-site IDs are local
/// to this frame. No proof objects or unchecked flags enter the wire format.</summary>
public sealed class EntryProof
{
    public ScalarProof Local { get; }
    public ImmutableDictionary<int, EntryProof> Calls { get; }
    public ImmutableDictionary<int, CompositionProof> Scalars { get; }
    public bool Truncated { get; }

    internal EntryProof(EntrySummary entry, ScalarComposition? library, int specializationSlots = 65536)
        : this(entry, library, [], new(specializationSlots)) { }

    private EntryProof(EntrySummary entry, ScalarComposition? library, ScalarProof.Value[] arguments,
        ProofBudget budget, int depth = 1)
    {
        var calls = ImmutableDictionary.CreateBuilder<int, EntryProof>();
        var scalars = ImmutableDictionary.CreateBuilder<int, CompositionProof>();
        bool truncated = false;
        Local = new(entry.Plan, null, arguments, (activity, facts) =>
        {
            if (activity.Name.StartsWith("scalar.", StringComparison.Ordinal))
            {
                if (budget.Exhausted)
                {
                    truncated = true;
                    return new(ScalarProof.Full(activity.Type));
                }
                var path = new CompositionProof(library!, activity.Name[7..], facts, budget);
                scalars.Add(activity.Id, path);
                truncated |= path.Stages.Any(p => p == null);
                return path.Output;
            }
            var child = entry.Dependencies.First(d => d.Name == activity.Name[5..]);
            if (depth >= 64 || !budget.Admit(child.Plan))
            {
                truncated = true;
                return new(ScalarProof.Full(activity.Type));
            }
            var proof = new EntryProof(child, library, facts, budget, depth + 1);
            calls.Add(activity.Id, proof);
            truncated |= proof.Truncated;
            return proof.Local.Output;
        });
        Calls = calls.ToImmutable();
        Scalars = scalars.ToImmutable();
        Truncated = truncated;
    }
}
