// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private enum Demand { Unused, Possible, Required }
    private sealed record Edge(int Id, string Role, bool Required);

    // An explanation describes this exact open snapshot. It never starts a
    // provider or substitutes a graph from the last successful compilation.
    public object ExplainData(JsonElement? position)
    {
        int? offset = position is { } p ? Offset(p) : null;
        int[] matches = [];
        object? graph = null, input = null;
        if (dataGraph != null)
        {
            DataVerifier.Verify(dataGraph);
            var main = Tree.Root.Functions.Single(fn => fn.Name.Text == "main");
            var source = new DataNode(0, "Source", TextKind.Text, [], main.Parameters[0].Span);
            var slots = ExplainSlots(dataGraph, source);
            input = slots[0];
            graph = new { dataGraph.Result, nodes = slots[1..] };
            if (offset is int cursor) matches = MatchingSlots(dataGraph, source, cursor);
        }
        return new
        {
            uri, version, profile = Profile, complete = graph != null, diagnostics = Diagnostics(),
            graph, input, matches, context = offset is int at ? SourceContext(at) : null,
            basis = "Static result demand before predicate evaluation or speculative scheduling."
        };
    }

    // Reverse topological order merges all consumers before visiting their
    // producer. A possible use cannot weaken an existing unconditional need.
    private object[] ExplainSlots(DataGraph graph, DataNode source)
    {
        var slots = new object[graph.Nodes.Length + 1];
        var needs = new Demand[slots.Length];
        var reasons = new string?[slots.Length];
        needs[graph.Result] = Demand.Required;
        reasons[graph.Result] = "Publishes the program result.";
        for (int id = graph.Nodes.Length; id >= 0; id--)
        {
            var node = id == 0 ? source : graph.Nodes[id - 1];
            var edges = new List<Edge>();
            var demand = needs[id];
            var reason = reasons[id] ?? "No dependency path from the result.";
            foreach (int guard in node.Guards)
            {
                Connect(Math.Abs(guard), guard > 0 ? "guardTrue" : "guardFalse", demand,
                    $"Tests whether slot {id} is enabled.");
                // A required After can be satisfied by a skipped operation.
                // Its predicate must settle, but its body is still conditional.
                if (demand == Demand.Required)
                {
                    demand = Demand.Possible;
                    reason = "A guard may skip this operation even though its status is required.";
                }
            }
            foreach (int prior in node.After)
                Connect(prior, "after", demand, $"Slot {id} waits for successful settlement or a guard skip.");
            if (node.Op == "Select")
            {
                Connect(node.Inputs[0], "condition", demand, $"Chooses the operand of slot {id}.");
                var alternative = demand == Demand.Unused ? Demand.Unused : Demand.Possible;
                Connect(node.Inputs[1], "then", alternative, $"Supplies slot {id} when its condition is nonzero.");
                Connect(node.Inputs[2], "else", alternative, $"Supplies slot {id} when its condition is zero.");
            }
            else
                foreach (int operand in node.Inputs)
                    Connect(operand, "input", demand, $"Supplies a value to slot {id}.");

            slots[id] = new
            {
                node.Id, node.Op, kind = Spelling(node.Kind), node.Inputs, node.After, node.Guards,
                node.Literal, node.Resource, node.Span, range = Range(node.Span), node.CallSites,
                demand = demand.ToString().ToLowerInvariant(), settlementRequired = needs[id] == Demand.Required,
                dependencies = edges, reason
            };

            void Connect(int producer, string role, Demand need, string why)
            {
                // Keep duplicate operand positions even when they share one slot.
                edges.Add(new(producer, role, need == Demand.Required));
                if (needs[producer] >= need) return;
                needs[producer] = need;
                reasons[producer] = why;
            }
        }
        return slots;
    }

    private int[] MatchingSlots(DataGraph graph, DataNode input, int offset)
    {
        if (offset == Tree.SourceText.Text.Length) return [];
        var syntax = Tree.FindNode(offset);
        if (syntax is FunctionSyntax fn && fn.Name.Span.Start <= offset && offset < fn.Name.Span.End)
        {
            if (fn.Name.Text == "main") return [graph.Result];
            bool Inside(TextSpan site) => fn.Span.Start <= site.Start && site.End <= fn.Span.End;
            return graph.Nodes.Where(n => Inside(n.Span) || n.CallSites.Any(Inside)).Select(n => n.Id).ToArray();
        }
        // The binding name and its keyword live outside the expression span.
        // Follow bare aliases to their declaration, stopping at a serial Copy.
        var binding = syntax as LetSyntax;
        if (syntax is ReferenceSyntax && SymbolAt(offset) is { } reference)
        {
            if (reference.Definition == input.Span) return [0];
            binding = Tree.FindNode(reference.Definition.Start) as LetSyntax;
        }
        var target = binding?.Expression;
        while (target != null && !graph.Nodes.Any(n => n.Span == target.Span))
        {
            if (target is ParenthesizedExpressionSyntax group)
            {
                target = group.Expression;
                continue;
            }
            if (target is not ReferenceExpressionSyntax alias ||
                SymbolAt(alias.Reference.Name.Span.Start) is not { } previous) break;
            if (previous.Definition == input.Span) return [0];
            if (Tree.FindNode(previous.Definition.Start) is not LetSyntax prior || prior.Span.End > alias.Span.Start)
                break;
            target = prior.Expression;
        }

        int smallest = int.MaxValue;
        var matches = new List<int>();
        Match(input.Id, input.Span);
        foreach (var node in graph.Nodes)
        {
            Match(node.Id, node.Span);
            foreach (var site in node.CallSites) Match(node.Id, site);
        }
        return matches.ToArray();

        void Match(int id, TextSpan span)
        {
            if (target != null ? span != target.Span : offset < span.Start || offset >= span.End) return;
            // Prefer the innermost operation over an enclosing Select. Keep
            // every expansion of that same site and all slots of a caller.
            if (span.Length > smallest) return;
            if (span.Length < smallest)
            {
                matches.Clear();
                smallest = span.Length;
            }
            if (matches.Count == 0 || matches[^1] != id) matches.Add(id);
        }
    }

    // A recovered name is useful while typing, independently of graph validity.
    // These references are lexical only. They make no claim about execution.
    private object SourceContext(int offset)
    {
        bool Contains(SyntaxNode node) => node.Span.Start <= offset &&
            (offset < node.Span.End || offset == node.Span.End && offset == Tree.SourceText.Text.Length);
        var fn = Tree.Root.Functions.FirstOrDefault(Contains);
        var binding = fn?.DescendantNodes().OfType<LetSyntax>().FirstOrDefault(Contains);
        var references = binding?.Expression.DescendantNodes().OfType<ReferenceSyntax>()
            .Where(r => !r.Name.IsMissing && ReadArgument(r.Name) == null)
            .Select(r => new { name = r.Name.Text, r.Span, definition = SymbolAt(r.Name.Span.Start)?.Definition })
            .Take(101).ToArray();
        var symbol = SymbolAt(offset);
        return new
        {
            offset, function = fn?.Name.Text, binding = binding?.Name.Text, span = binding?.Span,
            symbol = symbol == null ? null : new { symbol.Name, kind = symbol.Kind.ToString(), symbol.Definition },
            references = references?.Take(100) ?? [], referencesTruncated = references?.Length > 100
        };
    }
}
