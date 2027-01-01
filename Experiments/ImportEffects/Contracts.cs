// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace ImportEffects;

// All IDs denote closed fixture targets or canonical host resources, never DLL names to load.
internal readonly record struct Target(string Method, int Revision, string Artifact);
internal enum Resource { Stock = 1, Payment, Mail }
internal enum Access { Read = 1, SharedRead, Write }
internal enum Lifetime { OnReturn = 1, ScopedDrain, Untracked }
internal enum Failure { MayFail = 1, Infallible }
internal readonly record struct Touch(Resource Resource, Access Access);
internal sealed record Manifest(int Schema, Target Target, Lifetime Completion, Failure Failure,
    bool Opaque, ImmutableArray<Touch> Effects);

// A host review covers the adapter lifetime separately from the optional exact declaration.
internal sealed record Review(Target Target, Lifetime Completion, Manifest? Approved);

internal sealed class Contract
{
    public Lifetime Completion { get; }
    public Failure Failure { get; }
    public bool Opaque { get; }
    public ImmutableArray<Touch> Effects { get; }

    private Contract(Lifetime completion, Manifest? approved)
    {
        Completion = completion;
        Opaque = approved?.Opaque ?? true;
        Failure = Opaque ? Failure.MayFail : approved!.Failure;
        Effects = approved?.Effects ?? [];
    }

    public static Contract Admit(Target target, Review? host, Manifest? claim)
    {
        if (host is null || host.Target != target || string.IsNullOrWhiteSpace(target.Method)
            || target.Revision <= 0 || string.IsNullOrWhiteSpace(target.Artifact))
            throw new InvalidDataException("Missing or stale host binding");
        if (host.Completion is not (Lifetime.OnReturn or Lifetime.ScopedDrain))
            throw new InvalidDataException("No reviewed completion boundary");

        // A fence can replace missing precision only when the host still knows when work ends.
        if (claim is null) return new(host.Completion, null);
        if (claim.Schema != 1 || claim.Target != target || claim.Completion != host.Completion)
            throw new InvalidDataException("Claim does not match schema, target or completion");
        if (!Enum.IsDefined(claim.Failure) || claim.Effects.IsDefault
            || (!claim.Opaque && claim.Effects.IsEmpty))
            throw new InvalidDataException("Incomplete failure or effect declaration");

        var seen = new HashSet<Resource>();
        foreach (var touch in claim.Effects)
            if (!Enum.IsDefined(touch.Resource) || !Enum.IsDefined(touch.Access) || !seen.Add(touch.Resource))
                throw new InvalidDataException("Invalid or duplicate resource access");

        if (host.Approved is not { } reviewed) return new(host.Completion, null);
        if (reviewed.Effects.IsDefault || (reviewed with { Effects = claim.Effects }) != claim
            || !reviewed.Effects.SequenceEqual(claim.Effects))
            throw new InvalidDataException("Declaration changed since review");
        return new(host.Completion, claim);
    }

    public bool ConflictsWith(Contract other) =>
        Opaque || other.Opaque || Effects.Any(a => other.Effects.Any(b =>
            a.Resource == b.Resource && (a.Access != Access.SharedRead || b.Access != Access.SharedRead)));
}
