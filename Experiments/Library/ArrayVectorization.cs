// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using LoopValue = Monad.Library.ArrayLoops.Node;

namespace Monad.Library;

// Legality depends only on the checked graph. Targets may tighten the code
// size and minimum trip count budgets, never relax the arithmetic proof.
internal static class ArrayVectorization
{
    internal sealed record Strategy(CpuCatalog.Target Target, int ItemsPerBlock, string Reduction);
    internal sealed record Decision(Strategy[] Strategies, string? ScalarReason);

    // A complete stream with one consumer, no conditional/ordered outer
    // work and a bounded additive reduction. Check every stage, including
    // the extent and initial state, before extracting a standalone range.
    internal static LoopValue? Partition(ArrayLoops loops, Dictionary<LoopValue, Decision> decisions)
    {
        var last = IndependentReduction(loops);
        return last != null && last.Pipeline && decisions[last].Strategies.Length != 0 ? last : null;
    }

    // Legality shared by CPU ranges and Metal. A single unfiltered map
    // also qualifies, even when the CPU chooses its inline SIMD path.
    internal static LoopValue? IndependentReduction(ArrayLoops loops)
    {
        if (loops.Arity != 1 || loops.Result is not { Op: "Sum", CheckSum: false,
            Args: [{ Op: "Size", Args: [{ Op: "Map" } last] }, { Op: "Const" }, { Op: "Item" }] } ||
            last.Number != 4) return null;
        var stages = last.Stages();
        if (stages.Length != loops.Columns.Count ||
            stages[0].Args[0] is not { Op: "Length", Args: [{ Op: "Input" }] }) return null;
        foreach (var stage in stages)
            if (stage.Readers != 1 || stage.Ordered || stage.Materialize != null ||
                stage.Args[1].Op != "Empty" || stage.Parent != null &&
                stage.Args[0] is not { Op: "Size", Args: [{ Op: "Map" }] }) return null;
        return last;
    }

    internal static Decision Plan(LoopValue column, CpuCatalog catalog)
    {
        if (column.Materialize != null) return new([], column.Materialize);
        if (column.FeedsMap) return new([], "combined with consumer");
        // The last fused column has one forward sum reader. The scalar analysis
        // has already proved total elements and a non-overflowing sum.
        // Independently bound every regrouped partial, excluding the seed.
        bool words = column.Number == 8;
        ulong max = words ? 64 : column.Mask;
        int capacity = column.Capacity;
        if (max * (ulong)capacity > uint.MaxValue) return new([], "unproven lane bound");
        int cost = 0;
        bool CanPack(LoopValue n)
        {
            if (++cost > 32) return false;
            return n.Op switch
            {
                "Little" or "Big" => words,
                "Byte" or "Const" or "Item" => !words,
                "BitAnd" or "BitOr" or "BitXor" => CanPack(n.Args[0]) && CanPack(n.Args[1]),
                "Add" or "Mul" => !words && CanPack(n.Args[0]) && CanPack(n.Args[1]),
                _ => false
            };
        }
        var stages = column.Stages();
        if (stages[0].Parent != null) return new([], "buffered input");
        bool masked = false;
        foreach (var stage in stages)
        {
            if (!CanPack(stage.Args[2])) return new([], "element outside vector profile");
            if (stage.Filter is not { } filter) continue;
            masked = true;
            cost += 2; // comparison and mask
            if (!CanPack(filter.Args[0]) || !CanPack(filter.Args[1])) return new([], "filter outside vector profile");
        }
        var strategies = new List<Strategy>();
        foreach (var t in catalog.Targets)
        {
            if (cost > t.MaxElementNodes || t.MinimumBytes > capacity * column.Number) continue;
            // A group accumulates at most 8 set bits per byte per vector.
            // Widen before adding this group to the running uint lanes.
            int group = words ? t.WordVectors : 1;
            if (words && group * 8 > byte.MaxValue) continue;
            strategies.Add(new(t, 16 * group / (words ? 8 : 1),
                masked ? "masked-widening-sum" : !words ? "widening-sum" :
                t.Profile == CpuProfile.Arm64AdvSimd ? "byte-popcount" : "nibble-lookup"));
        }
        return new([.. strategies], strategies.Count == 0 ? "CPU catalog budget" : null);
    }
}
