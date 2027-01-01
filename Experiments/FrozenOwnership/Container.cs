// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Monad.Computation;

namespace FrozenOwnership;

// Closed member bodies. No trusted annotation, arbitrary CLR method or
// unchecked library type can enter this instruction set.
public enum Body
{
    Length, At, CopyOut,
    ReturnBacking, Write, CaptureWriter, HostCall
}

public sealed record Member(string Name, Body Body);
public sealed record Definition(string Name, string Element, ImmutableArray<Member> Members);

/// <summary>All definitions in a family are checked together. A nominal
/// element belongs to this exact checked family, including its methods.</summary>
public sealed class Family
{
    public const int MaxLength = 65_536;
    private readonly Dictionary<string, (string Element, Dictionary<string, Body> Members)> types =
        new(StringComparer.Ordinal);

    public Family(params Definition[] definitions)
    {
        if (definitions is not { Length: > 0 and <= 64 }) throw new InvalidDataException("Expected 1..64 types.");
        foreach (var d in definitions)
        {
            var members = new Dictionary<string, Body>(StringComparer.Ordinal);
            if (d == null || !EntryRegistry.Qualified(d.Name) ||
                (d.Element != "int" && !EntryRegistry.Qualified(d.Element)) ||
                !types.TryAdd(d.Name, (d.Element, members)) ||
                d.Members.IsDefaultOrEmpty || d.Members.Length > 32)
                throw new InvalidDataException("Invalid nominal container definition.");
            foreach (var member in d.Members)
                if (member == null || string.IsNullOrWhiteSpace(member.Name) || member.Name.Length > 200 ||
                    !members.TryAdd(member.Name, member.Body) ||
                    member.Body is not (Body.Length or Body.At or Body.CopyOut))
                    throw new InvalidDataException($"Unsafe or duplicate member of {d.Name}.");
        }

        // Check transitive element closure even for empty containers.
        foreach (var root in types.Keys)
        {
            var path = new HashSet<string>(StringComparer.Ordinal);
            for (string type = root; type != "int"; type = Element(type))
                if (!path.Add(type)) throw new InvalidDataException($"Recursive storage at {type}.");
        }
    }

    internal string Element(string type) => type != null && types.TryGetValue(type, out var d)
        ? d.Element : throw new InvalidDataException($"Unknown container {type}.");

    internal Body Lookup(string type, string member) => types[type].Members.TryGetValue(member, out var body)
        ? body : throw new InvalidDataException($"Unknown member {type}.{member}.");
}

public sealed class Frozen
{
    // Test witness only. Equal tokens mean reference-identical arrays.
    // The token has no path back to the array.
    private static readonly ConditionalWeakTable<Array, object> tokens = new();
    internal object StorageToken => tokens.GetValue(data, static _ => new object());

    private readonly Family family;
    private readonly Array data;
    public string Type { get; }

    private Frozen(Family family, string type, Array data) =>
        (this.family, Type, this.data) = (family, type, data);

    public object Invoke(string member, int index = 0) => family.Lookup(Type, member) switch
    {
        Body.Length => data.Length,
        Body.At => data.GetValue(index)!,
        Body.CopyOut => data.Clone(), // every child is already frozen
        _ => throw new InvalidDataException("Unsafe member.")
    };

    /// <summary>Revocable exclusive capability. All aliases of this handle
    /// share a single state. There is no public writable array accessor.</summary>
    public sealed class Draft
    {
        private readonly Family family;
        private readonly string type;
        private readonly Lock gate = new();
        private Array? storage;
        private Array Live => storage ?? throw new ObjectDisposedException(nameof(Draft));
        internal object StorageToken { get { lock (gate) return tokens.GetValue(Live, static _ => new object()); } }

        public Draft(Family family, string type, int length)
        {
            if (length is < 0 or > Family.MaxLength) throw new InvalidDataException("Invalid length.");
            this.family = family;
            this.type = type;
            storage = family.Element(type) == "int" ? new int[length] : new Frozen[length];
        }

        public static Draft CopyIn(Family family, string type, int[] retained)
        {
            if (family.Element(type) != "int") throw new InvalidDataException("Copy requires integer elements.");
            var result = new Draft(family, type, retained.Length);
            retained.CopyTo(result.storage!, 0);
            return result;
        }

        public void Set(int index, int value)
        {
            lock (gate)
            {
                if (Live is not int[] items) throw new InvalidDataException("Expected integer elements.");
                items[index] = value;
            }
        }

        public void Move(int index, Draft child)
        {
            lock (gate)
            {
                if (Live is not Frozen[] items || items[index] != null ||
                    child.family != family || child.type != family.Element(type))
                    throw new InvalidDataException("Expected one matching child per slot.");
                // Locks follow the checked acyclic type graph. Consume the
                // child only after all target checks have succeeded.
                items[index] = child.Freeze();
            }
        }

        public Frozen Freeze()
        {
            lock (gate)
            {
                if (Live is Frozen[] items && Array.IndexOf(items, null) >= 0)
                    throw new InvalidDataException("Uninitialized child.");
                var result = new Frozen(family, type, Live);
                storage = null;
                return result;
            }
        }
    }
}
