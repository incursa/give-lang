// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace FrozenContracts;

public enum Access { Infer, Readable, Writable, Frozen }
public enum Visibility { Private, Public, Import }
public enum UseKind { Read, Write, Escape }
[Flags] public enum External { None = 0, Clock = 1, File = 2, Network = 4 }

// Bit 0 denotes the receiver. Bit i denotes parameter i, starting at 1.
public readonly record struct Effects(uint Writes = 0, uint Escapes = 0, External Outside = External.None)
{
    internal bool Covers(Effects other) => (other.Writes & ~Writes) == 0 &&
        (other.Escapes & ~Escapes) == 0 && (other.Outside & ~Outside) == 0;
}

public abstract record Fact;
public sealed record Use(int Slot, UseKind Kind) : Fact;
public sealed record Observe(External Effect) : Fact;
public sealed record Call(string Target, ImmutableArray<int> Arguments) : Fact;
public sealed record Method(string Name, Visibility Visibility, ImmutableArray<Access> Ports,
    ImmutableArray<Fact> Body, Effects? Declaration = null);

public sealed class Summary
{
    public ImmutableArray<Access> Ports { get; }
    public Effects Contract { get; }
    public Effects? Implementation { get; }
    public bool WritesLocal { get; }
    public bool ReachesImport { get; }

    internal Summary(ImmutableArray<Access> ports, Effects contract, Effects? implementation,
        bool writesLocal, bool reachesImport) =>
        (Ports, Contract, Implementation, WritesLocal, ReachesImport) =
        (ports, contract, implementation, writesLocal, reachesImport);

    public bool Accepts(params Access[] actual)
    {
        if (actual.Length != Ports.Length) return false;
        for (int i = 0; i < actual.Length; i++)
            if (!Compatible(actual[i], Ports[i])) return false;
        return true;
    }

    internal static bool Compatible(Access actual, Access required) =>
        actual is Access.Frozen or Access.Writable or Access.Readable &&
        (required == Access.Readable || actual == required);

    // An admission test for immutable inputs. The evaluator must separately
    // check bounds, termination and the type and ownership of the result.
    public bool CanStage(params Access[] actual) => Contract == default && !ReachesImport &&
        Accepts(actual) && actual.All(a => a == Access.Frozen);
}

public static class Analysis
{
    // One fresh, private writable list per activation. It has no input aliases.
    public const int Local = -1;
    private const External Known = External.Clock | External.File | External.Network;

    private sealed class State(Method method)
    {
        internal Method Method { get; } = method;
        internal Access[] Ports { get; } = method.Ports.Select(p => p == Access.Infer ? Access.Readable : p).ToArray();
        internal Effects Body;
        internal Effects Contract => Method.Declaration ?? Body;
        internal bool LocalWrite;
        internal bool Import = method.Visibility == Visibility.Import;
    }

    public static ImmutableDictionary<string, Summary> Check(params Method[] methods)
    {
        if (methods is not { Length: >= 1 and <= 64 }) throw new InvalidDataException("Expected 1..64 methods.");
        var states = new Dictionary<string, State>(StringComparer.Ordinal);
        foreach (var m in methods)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 200 ||
                m.Ports.IsDefaultOrEmpty || m.Ports.Length > 16 || m.Body.IsDefault || m.Body.Length > 64 ||
                !Enum.IsDefined(m.Visibility) || m.Ports.Any(p => !Enum.IsDefined(p)) ||
                (m.Visibility == Visibility.Private) != (m.Declaration == null) ||
                (m.Visibility != Visibility.Private && m.Ports.Contains(Access.Infer)) ||
                (m.Visibility == Visibility.Import && !m.Body.IsEmpty) ||
                !states.TryAdd(m.Name, new State(m)))
                throw new InvalidDataException("Invalid, incomplete or duplicate method contract.");
            if (m.Declaration is { } declared)
            {
                if (((declared.Writes | declared.Escapes) >> m.Ports.Length) != 0 || (declared.Outside & ~Known) != 0)
                    throw new InvalidDataException($"Invalid effect mask for {m.Name}.");
                for (int i = 0; i < m.Ports.Length; i++)
                    if ((declared.Writes & 1u << i) != 0 && m.Ports[i] != Access.Writable ||
                        (declared.Escapes & 1u << i) != 0 && m.Ports[i] == Access.Readable)
                        throw new InvalidDataException($"Effect contradicts {m.Name} port {i}.");
            }
        }

        // Each bit grows at most once. An inferred port starts readable and
        // can specialize once. Frozen and writable demands never join.
        bool changed;
        do
        {
            changed = false;
            foreach (var s in states.Values) changed |= Visit(s, states);
        } while (changed);

        return states.ToImmutableDictionary(p => p.Key, p =>
        {
            var s = p.Value;
            return new Summary([.. s.Ports], s.Contract, s.Method.Visibility == Visibility.Import
                ? null : s.Body, s.LocalWrite, s.Import);
        }, StringComparer.Ordinal);
    }

    private static bool Visit(State s, Dictionary<string, State> states)
    {
        bool changed = false;
        var old = (s.Body, s.LocalWrite, s.Import);
        InvalidDataException Error(string reason) => new($"{s.Method.Name}: {reason}");

        void Demand(int slot, Access required, bool write, bool escape)
        {
            if (slot == Local)
            {
                if (required == Access.Frozen || escape) throw Error("Local may escape or requires freezing.");
                s.LocalWrite |= write;
                return;
            }
            if (slot < 0 || slot >= s.Ports.Length) throw Error("Invalid slot.");
            if (!Summary.Compatible(s.Ports[slot], required))
            {
                if (s.Method.Ports[slot] != Access.Infer || s.Ports[slot] != Access.Readable)
                    throw Error($"Port {slot} cannot satisfy {required}.");
                s.Ports[slot] = required;
                changed = true;
            }
            uint mask = 1u << slot;
            if (write) s.Body = s.Body with { Writes = s.Body.Writes | mask };
            if (escape) s.Body = s.Body with { Escapes = s.Body.Escapes | mask };
        }

        foreach (var fact in s.Method.Body)
        {
            switch (fact)
            {
                case Use(var slot, UseKind.Read): Demand(slot, Access.Readable, false, false); break;
                case Use(var slot, UseKind.Write): Demand(slot, Access.Writable, true, false); break;
                // A direct escape publishes a writable alias. A frozen reference
                // may be retained only through an explicitly frozen contract.
                case Use(var slot, UseKind.Escape):
                    Demand(slot, slot >= 0 && slot < s.Ports.Length && s.Method.Ports[slot] == Access.Frozen
                        ? Access.Frozen : Access.Writable, false, true);
                    break;
                case Observe(var effect) when effect != External.None && (effect & ~Known) == 0:
                    s.Body = s.Body with { Outside = s.Body.Outside | effect };
                    break;
                case Call(var target, var args) when target != null && states.TryGetValue(target, out var child)
                    && !args.IsDefault && args.Length == child.Ports.Length:
                    // Public and imported boundaries always use the declaration,
                    // even if this particular implementation writes less.
                    var contract = child.Contract;
                    for (int i = 0; i < args.Length; i++)
                        Demand(args[i], child.Ports[i], (contract.Writes & 1u << i) != 0,
                            (contract.Escapes & 1u << i) != 0);
                    s.Body = s.Body with { Outside = s.Body.Outside | contract.Outside };
                    s.Import |= child.Import;
                    s.LocalWrite |= child.LocalWrite;
                    break;
                default: throw Error("Unknown fact, effect, call or arity.");
            }
        }
        if (!s.Contract.Covers(s.Body)) throw Error("Body exceeds declared effects.");
        return changed || old != (s.Body, s.LocalWrite, s.Import);
    }
}
