// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using static Monad.Compiler.TextKind;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Adapt the fully bound graph to the existing streaming contracts. The
        // first edge must form one continuous path, including across helpers.
        // No branch, second consumer or barrier may be silently erased.
        private GiveAnalysis LowerCollection(Definition main, DataGraph graph)
        {
            bool records = main.Parameters is [Lines];
            if (!records && main.Parameters is not [Bytes])
                return Unsupported(main.Syntax, "A streaming plan requires one lines or bytes source.");
            int current = 1, width = 0, bins = 1;
            int? take = null;
            string? framing = null, decode = null, reduction = null;
            SegmentSlice? slice = null;
            bool widened = false, predicateChecked = false;
            MapPlan? predicate = null;
            var stages = ImmutableArray.CreateBuilder<PipelineStage>();
            var maps = new Dictionary<string, MapPlan>(StringComparer.Ordinal);

            MapPlan Map(string name)
            {
                if (maps.TryGetValue(name, out var map)) return map;
                var fn = functions[name];
                if (fn.Size!.Value.Nodes >= MaxSteps)
                    throw new InvalidDataException("Stage exceeds 256 slots including its input.");
                var item = ProjectFields(ExpandEntry(fn));
                if (item.Nodes.Any(CollectionNode) || item.Nodes.Any(n => n.Kind != Int))
                    throw new InvalidDataException("Streaming stages currently support closed int operations only.");
                return maps[name] = MapPlan.Create(PurePlan(item));
            }

            foreach (var node in graph.Nodes)
            {
                if (!CollectionNode(node)) continue;
                if (node.Inputs.IsEmpty || node.Inputs[0] != current || !node.After.IsEmpty ||
                    !node.Guards.IsEmpty || widened && node.Op is not ("Sum" or "Indexed") ||
                    take != null && node.Op is not ("Widen" or "Sum" or "Indexed" or "Histogram"))
                    return Reject(node, "Expected one unguarded chain with a single optional terminal Take.");
                current = node.Id;
                int Bound(int i)
                {
                    // Reject a captured parameter even if this particular fold
                    // would skip it. Only arithmetic failure depends on demand.
                    var seen = new HashSet<int>();
                    void Closed(int id)
                    {
                        if (!seen.Add(id)) return;
                        var source = graph.Nodes[id - 1];
                        if (source.Op == "Parameter" || source.Kind is not (Int or Long or Bool))
                            throw new InvalidDataException("Expected a closed integer bound.");
                        foreach (int input in source.Inputs) Closed(input);
                        foreach (int guard in source.Guards) Closed(Math.Abs(guard));
                        foreach (int edge in source.After) Closed(edge);
                    }
                    Closed(node.Inputs[i]);
                    return ConstantInteger(graph with { Result = node.Inputs[i] });
                }
                try
                {
                    switch (node.Op)
                    {
                        case "Decode":
                            decode = node.Resource;
                            break;
                        case "Segments" or "Packets":
                            framing = node.Op == "Packets" ? SegmentPlan.PacketContract : SegmentPlan.Contract;
                            width = Bound(1);
                            break;
                        case "Slice" when slice == null:
                            slice = new(Bound(1), Bound(2));
                            break;
                        case "CountWhere" or "WrappingCountWhere":
                            predicate = Map(node.Resource!);
                            predicateChecked = node.Op == "CountWhere";
                            reduction = "countWhere";
                            break;
                        case "SumBytes" or "Lengths":
                            reduction = node.Op == "Lengths" ? "lengths" : "sumBytes";
                            break;
                        case "Take":
                            take = Bound(1);
                            break;
                        case "Widen":
                            widened = true;
                            break;
                        case "Histogram":
                            bins = Bound(1);
                            reduction = "histogram";
                            break;
                        case "Sum":
                            reduction = "sum";
                            break;
                        case "Indexed":
                            break;
                        default:
                            if (!IsCollectionStage(node.Op, true))
                                return Reject(node, "Operation cannot be represented by this streaming plan.");
                            var action = Stage(node.Op, node.Resource!, true);
                            stages.Add(new(action.Kind, Map(action.Name), action.Checked));
                            break;
                    }
                }
                catch (Exception e) when (e is InvalidDataException or ArithmeticException or ArgumentOutOfRangeException)
                {
                    return Reject(node, e.Message);
                }
            }

            if (current != graph.Result || reduction == null)
                return Unsupported(main.Syntax, "Expected a terminal reduction of the complete collection.");
            if (records && decode != null && graph.Nodes[current - 1].Op is "Sum" or "Histogram")
            {
                if (!stages.Any(s => s.Kind == "map"))
                    stages.Add(new("map", MapPlan.Create(Plan.Create(
                        [new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)], 1)), true));
                return new(PipelinePlan.Explicit(new("Lines.NextBlock", "Lines.NextLine", 1),
                    decode, stages.ToImmutable(), take, reduction, bins), []);
            }
            if (!records && framing != null && graph.Nodes[current - 1].Op == "Indexed")
                return new(null, [], new SegmentPlan(framing, width, slice, reduction, predicate,
                    predicateChecked, stages.ToImmutable(), take));
            return Unsupported(main.Syntax, "Expected Sum, Histogram or Indexed as the result.");

            static GiveAnalysis Reject(DataNode node, string reason) =>
                new(null, [new("GV3000", reason, node.Span)]);
        }
    }
}
