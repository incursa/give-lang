// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace FrozenOwnership;

/// <summary>Bounded straight-line constructor. Handles are zero-based
/// instruction positions. Every operand must name an earlier definition.</summary>
public abstract record Step;
public sealed record Allocate(string Type, int Length) : Step;
public sealed record Retain(string Type, int[] Original) : Step;
public sealed record Copy(int Source) : Step;
public sealed record Set(int Owner, int Index, int Value) : Step;
public sealed record Move(int Owner, int Index, int Child) : Step;
public sealed record Alias(int Owner) : Step;
public sealed record Freeze(int Owner) : Step;

public static class Construction
{
    private const int MaxCells = 1_048_576;

    // Null means absent or consumed. A retained external buffer is never
    // transferable. Only allocation and explicit copy create a live owner.
    private sealed record Slot(string Type, int Length, int[]? External, HashSet<int>? Children);

    public static Frozen Build(Family family, params Step[] instructions)
    {
        if (instructions is not { Length: > 0 and <= 256 })
            throw new InvalidDataException("Expected 1..256 constructor instructions.");
        var steps = (Step[])instructions.Clone();
        Check(family, steps);
        var drafts = new Frozen.Draft[steps.Length];
        for (int i = 0; i < steps.Length; i++)
        {
            switch (steps[i])
            {
                case Allocate a: drafts[i] = new(family, a.Type, a.Length); break;
                case Retain: break;
                case Copy c:
                    var source = (Retain)steps[c.Source];
                    drafts[i] = Frozen.Draft.CopyIn(family, source.Type, source.Original);
                    break;
                case Set s: drafts[s.Owner].Set(s.Index, s.Value); break;
                case Move m: drafts[m.Owner].Move(m.Index, drafts[m.Child]); break;
                case Freeze f: return drafts[f.Owner].Freeze();
                default: throw new InvalidDataException("Unverified construction.");
            }
        }
        throw new InvalidDataException("Missing publication.");
    }

    private static void Check(Family family, Step[] steps)
    {
        var slots = new Slot?[steps.Length];
        int cells = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            InvalidDataException Error(string why) => new($"Step {i}: {why}");
            Slot Get(int id) => id >= 0 && id < i && slots[id] is { } slot
                ? slot : throw Error("Unknown or consumed handle.");
            Slot Owner(int id)
            {
                var slot = Get(id);
                return slot.External == null ? slot : throw Error("Retained input requires Copy.");
            }
            Slot Take(int id)
            {
                var slot = Owner(id);
                if (slot.Children != null && slot.Children.Count != slot.Length)
                    throw Error("Missing child.");
                slots[id] = null;
                return slot;
            }

            switch (steps[i])
            {
                case Allocate a:
                    if (a.Length is < 0 or > Family.MaxLength) throw Error("Invalid length.");
                    slots[i] = new(a.Type, a.Length, null, family.Element(a.Type) == "int" ? null : []);
                    cells += a.Length;
                    break;
                case Retain r:
                    if (r.Original == null || r.Original.Length > Family.MaxLength || family.Element(r.Type) != "int")
                        throw Error("Expected bounded external integers.");
                    slots[i] = new(r.Type, r.Original.Length, r.Original, null);
                    break;
                case Copy c:
                    var source = Get(c.Source);
                    if (source.External == null) throw Error("Expected a retained source.");
                    slots[i] = source with { External = null };
                    cells += source.Length;
                    break;
                case Set s:
                    var target = Owner(s.Owner);
                    if (target.Children != null || s.Index < 0 || s.Index >= target.Length)
                        throw Error("Expected an integer slot.");
                    break;
                case Move m:
                    var parent = Owner(m.Owner);
                    if (parent.Children == null || m.Index < 0 || m.Index >= parent.Length ||
                        m.Owner == m.Child || family.Element(parent.Type) != Owner(m.Child).Type ||
                        !parent.Children.Add(m.Index))
                        throw Error("Invalid or repeated child move.");
                    Take(m.Child);
                    break;
                case Freeze f when i == steps.Length - 1:
                    Take(f.Owner);
                    if (slots.Any(s => s is { External: null })) throw Error("Orphaned allocation.");
                    return;
                case Alias: throw Error("Writable aliases are forbidden.");
                default: throw Error("Unsupported operation or early publication.");
            }
            if (cells > MaxCells) throw Error("Construction exceeds the cell budget.");
        }
        throw new InvalidDataException("Missing final freeze.");
    }
}
