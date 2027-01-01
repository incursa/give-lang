// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using FrozenContracts;
using Monad.Computation;

namespace FrozenEffects;

// Candidate policy for new API shapes only. No parser or serialized tags.
[Flags] public enum Mark { Read = 0, Mut = 1, Escape = 2, Frozen = 4, Infer = 8 }
public sealed record Bound(ImmutableArray<Mark> Ports, ImmutableArray<string> Uses = default);
public sealed record Routine(string Name, Visibility Visibility, Bound Signature, ImmutableArray<Fact> Body);
public sealed record Host(string Name) : Fact;
public sealed record Validator(string Name, ImmutableArray<int> Arguments) : Fact;

// One closed specialization of a higher-order call. Captures precede ordinary
// callback arguments in the flattened target signature.
public sealed record Apply(string Target, ImmutableArray<int> Captures, ImmutableArray<int> Arguments,
    Bound Limit, bool Retained = false) : Fact;

public sealed class Signature
{
    private readonly Summary checkedBody;
    public ImmutableArray<Access> Ports => checkedBody.Ports;
    public uint Mutates => checkedBody.Contract.Writes;
    public uint Escapes => checkedBody.Contract.Escapes;
    public bool LocalMutation => checkedBody.WritesLocal;
    public ImmutableSortedSet<string> Uses { get; }
    public bool CanStage(params Access[] actual) => Uses.IsEmpty && checkedBody.CanStage(actual);

    private Signature(Summary summary, ImmutableSortedSet<string> uses) =>
        (checkedBody, Uses) = (summary, uses);

    // This extra constraint can reject a link. It grants no bindings and
    // never adds a graph edge, guard, root or argument demand.
    public void CheckRequirements(EntryPackage package, string entry)
    {
        foreach (var host in package.Analyze(entry).Requirements)
            if (!Uses.Contains(host.Name)) throw new InvalidDataException($"Missing use of {host.Name}.");
    }

    public static ImmutableDictionary<string, Signature> Analyze(ImmutableArray<string> catalog,
        params Routine[] routines)
    {
        if (catalog.IsDefault || catalog.Length > 64 || routines is not { Length: > 0 and <= 64 })
            throw new InvalidDataException("Expected a bounded host catalog and 1..64 routines.");
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in catalog)
            if (!EntryRegistry.Qualified(name) || !name.StartsWith("host.", StringComparison.Ordinal) || !known.Add(name))
                throw new InvalidDataException("Invalid or duplicate host name.");

        var methods = new List<Method>();
        var uses = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var direct = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var callbacks = new List<Apply>();
        foreach (var routine in routines)
        {
            if (routine?.Signature == null || string.IsNullOrWhiteSpace(routine.Name) ||
                routine.Body.IsDefault || routine.Body.Length > 64 ||
                routine.Visibility == Visibility.Import && (!routine.Body.IsEmpty || routine.Signature.Uses.IsDefault))
                throw new InvalidDataException("Incomplete routine or import.");
            bool infer = routine.Visibility == Visibility.Private;
            var (ports, effects) = Decode(routine.Signature, infer);
            if (infer && !routine.Signature.Uses.IsDefault || !uses.TryAdd(routine.Name, Names(routine.Signature.Uses)))
                throw new InvalidDataException("Expected a unique routine and inferred private uses.");

            var names = direct[routine.Name] = new(StringComparer.Ordinal);
            var body = ImmutableArray.CreateBuilder<Fact>();
            foreach (var fact in routine.Body)
            {
                switch (fact)
                {
                    case Host h when known.Contains(h.Name):
                        names.Add(h.Name);
                        break;
                    case Validator v:
                        body.Add(new Call(v.Name, v.Arguments));
                        break;
                    case Apply a when !a.Captures.IsDefault && !a.Arguments.IsDefault &&
                        a.Captures.Length <= 16 && a.Arguments.Length <= 16 && a.Limit != null:
                        callbacks.Add(a);
                        body.Add(new Call(a.Target, [.. a.Captures, .. a.Arguments]));
                        if (a.Retained)
                            foreach (int slot in a.Captures) body.Add(new Use(slot, UseKind.Escape));
                        break;
                    case Use or Call:
                        body.Add(fact);
                        break;
                    default: throw new InvalidDataException("Unknown implementation or unnamed host effect.");
                }
            }
            methods.Add(new(routine.Name, routine.Visibility, ports, body.ToImmutable(), infer ? null : effects));
        }

        // Reuse the capability fixed point for aliases, local ownership,
        // callbacks, declared mutation and escapes. Names stay exact here.
        var summaries = Analysis.Check([.. methods]);
        bool changed;
        do
        {
            changed = false;
            foreach (var m in methods)
            {
                var possible = direct[m.Name];
                foreach (var c in m.Body.OfType<Call>()) possible.UnionWith(uses[c.Target]);
                var visible = uses[m.Name];
                if (m.Visibility == Visibility.Private)
                {
                    int count = visible.Count;
                    visible.UnionWith(possible);
                    changed |= visible.Count != count;
                }
                else if (!possible.IsSubsetOf(visible))
                    throw new InvalidDataException($"Undeclared host operation in {m.Name}.");
            }
        } while (changed);

        foreach (var app in callbacks)
        {
            var callback = summaries[app.Target];
            var (ports, limit) = Decode(app.Limit, false);
            if (callback.ReachesImport || !callback.Accepts([.. ports]) ||
                (callback.Contract.Writes & ~limit.Writes) != 0 ||
                (callback.Contract.Escapes & ~limit.Escapes) != 0 ||
                !uses[app.Target].IsSubsetOf(Names(app.Limit.Uses)))
                throw new InvalidDataException($"Callback {app.Target} exceeds its bound or has unknown code.");
        }
        return summaries.ToImmutableDictionary(p => p.Key,
            p => new Signature(p.Value, uses[p.Key].ToImmutableSortedSet(StringComparer.Ordinal)), StringComparer.Ordinal);

        HashSet<string> Names(ImmutableArray<string> names)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names.AsSpan())
                if (!known.Contains(name) || !result.Add(name))
                    throw new InvalidDataException("Unknown or duplicate host operation.");
            return result;
        }
    }

    private static (ImmutableArray<Access>, Effects) Decode(Bound bound, bool infer)
    {
        if (bound.Ports.IsDefaultOrEmpty || bound.Ports.Length > 16 ||
            !bound.Uses.IsDefault && bound.Uses.Length > 64)
            throw new InvalidDataException("Invalid signature size.");
        var ports = ImmutableArray.CreateBuilder<Access>(bound.Ports.Length);
        uint writes = 0, escapes = 0;
        foreach (var mark in bound.Ports)
        {
            var access = mark switch
            {
                Mark.Infer when infer => Access.Infer,
                Mark.Read => Access.Readable,
                Mark.Mut or (Mark.Mut | Mark.Escape) => Access.Writable,
                Mark.Frozen or (Mark.Frozen | Mark.Escape) => Access.Frozen,
                _ => throw new InvalidDataException("Invalid port marker.")
            };
            if ((mark & Mark.Mut) != 0) writes |= 1u << ports.Count;
            if ((mark & Mark.Escape) != 0) escapes |= 1u << ports.Count;
            ports.Add(access);
        }
        return (ports.MoveToImmutable(), new Effects(writes, escapes));
    }
}
