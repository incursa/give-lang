// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;

namespace Monad.Computation;

/// <summary>Each bit in a demand mask denotes one node in a preorder walk.
/// A record's first bit requests construction only. Its fields occupy
/// consecutive subtrees, independent of the wire's scalar leaf offsets.</summary>
internal static class ProductDemand
{
    internal static ImmutableArray<int> Analyze(Plan plan, Dictionary<int, EntrySummary> calls, int arity,
        Dictionary<string, (RecordLayout Layout, string Origin)> records,
        out ImmutableArray<ImmutableArray<BigInteger>> projections)
    {
        var full = new BigInteger[plan.Steps.Length + 1];
        var width = new int[full.Length];
        var offsets = new int[full.Length];
        int argumentWords = 0;
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            int size = records.TryGetValue(a.Type, out var value) ? value.Layout.DemandWidth : 1;
            width[a.Id] = size;
            full[a.Id] = (BigInteger.One << size) - 1;
            if (a.Id <= arity) argumentWords += (size + 63) / 64;
            if (!a.Name.StartsWith("Field.", StringComparison.Ordinal)) continue;
            var layout = records[plan.Steps[a.Inputs[0] - 1].Activity.Type].Layout;
            int leaf = int.Parse(a.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);
            int offset = 1;
            foreach (var field in layout.Fields)
            {
                if (field.Offset == leaf) break;
                offset += field.Child?.DemandWidth ?? 1;
            }
            offsets[a.Id] = offset;
        }
        var possible = new bool[full.Length];
        var demand = new BigInteger[full.Length];
        int nodes = width[plan.Result];
        // Bound both traversal work and retained 64-bit words. The full-result
        // pass is conservative when a call cannot afford per-node transfers.
        int work = plan.Steps.Sum(s => 1 + s.Activity.Inputs.Length + s.Activity.After.Length + s.Activity.Guards.Length);
        bool specialize = arity != 0 && (long)work * nodes <= 65536 && (long)argumentWords * nodes <= 4096;
        int count = specialize ? nodes : 1;
        var parameters = ImmutableArray.CreateBuilder<ImmutableArray<BigInteger>>(count);
        for (int bit = 0; bit < count; bit++)
        {
            Array.Clear(demand);
            foreach (int root in plan.Roots)
                demand[root] = root == plan.Result && specialize ? BigInteger.One << bit : full[root];
            for (int index = plan.Steps.Length - 1; index >= 0; index--)
            {
                var step = plan.Steps[index];
                var a = step.Activity;
                var fields = demand[a.Id];
                if (fields.IsZero) continue;
                possible[a.Id] = true;
                if (step.Previous is int previous) demand[previous] = full[previous];
                foreach (int prior in step.Predecessors.AsSpan()) demand[prior] = full[prior];
                foreach (int after in a.After) demand[after] = full[after];
                foreach (int guard in a.Guards) demand[Math.Abs(guard)] = 1;

                if (a.Name == "Record")
                {
                    int offset = 1;
                    foreach (int input in a.Inputs)
                    {
                        demand[input] |= (fields >> offset) & full[input];
                        offset += width[input];
                    }
                }
                else if (a.Name == "RecordReady") demand[a.Inputs[0]] |= BigInteger.One;
                else if (offsets[a.Id] != 0) demand[a.Inputs[0]] |= fields << offsets[a.Id];
                else if (a.Name == "Copy") demand[a.Inputs[0]] |= fields;
                else if (a.Form == Form.Select)
                {
                    demand[a.Inputs[0]] = 1;
                    demand[a.Inputs[1]] |= fields;
                    demand[a.Inputs[2]] |= fields;
                }
                else if (calls.TryGetValue(a.Id, out var child))
                {
                    if (child.ProjectedArguments.IsDefault)
                        foreach (int arg in child.RequiredArguments) demand[a.Inputs[arg]] = full[a.Inputs[arg]];
                    else
                        for (var bits = fields; !bits.IsZero; bits &= bits - 1)
                        {
                            var transfer = child.ProjectedArguments[(int)BigInteger.TrailingZeroCount(bits)];
                            for (int i = 0; i < a.Inputs.Length; i++) demand[a.Inputs[i]] |= transfer[i];
                        }
                }
                else foreach (int input in a.Inputs) demand[input] = full[input];
            }
            if (specialize) parameters.Add([.. demand.AsSpan(1, arity)]);
        }
        projections = specialize ? parameters.MoveToImmutable() : default;
        return [.. Enumerable.Range(1, plan.Steps.Length).Where(id => possible[id])];
    }
}
