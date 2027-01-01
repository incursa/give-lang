// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private sealed record LoopPart(int Root, int[] Nodes, int[] Arguments);

        // Keep the loop ABI, visit count and state transition in their original
        // step. A private call can stand in for a pure expression if none of
        // its intermediate cells escape. Its arguments remain lazy references.
        private static ImmutableArray<NamedPlan> PartitionStep(string name, ImmutableArray<Activity> body,
            int result, ApplicationSites? sites, TextSpan[]? spans, int parameters)
        {
            ImmutableArray<NamedPlan> Intact()
            {
                var plan = Plan.Create(body, result);
                sites?.Remember([new(name, plan)], spans!, false);
                return [new(name, plan)];
            }
            if (body.Any(a => a.Effect != Effect.Pure || a.Type == "view")) return Intact();

            var uses = new int[body.Length + 1];
            uses[result]++;
            foreach (var a in body)
            {
                foreach (int id in a.Inputs) uses[id]++;
                foreach (int id in a.Guards) uses[Math.Abs(id)]++;
                foreach (int id in a.After) uses[id]++;
            }

            // Bound compiler work separately from the number of plans. Search
            // in topological order, then prefer larger, disjoint expressions.
            int budget = MaxSteps * 4096;
            var candidates = new List<LoopPart>();
            foreach (var root in body)
            {
                if (!Movable(root)) continue;
                var pending = new Stack<int>();
                var incoming = new Dictionary<int, int>();
                var nodes = new List<int>();
                pending.Push(root.Id);
                while (pending.TryPop(out int id))
                {
                    var a = body[id - 1];
                    nodes.Add(id);
                    // The call tests the common guard prefix. A branch inside
                    // the expression keeps its own signed predicates.
                    foreach (int input in a.Inputs) Include(input);
                    foreach (int g in a.Guards.AsSpan(root.Guards.Length..)) Include(Math.Abs(g));
                }
                if (budget < 0) return Intact();
                if (nodes.Count < 2 || incoming.Count > MaxParameters ||
                    nodes.Count + incoming.Count > MaxSteps) continue;
                // A guarded select arm cannot be an argument to a call outside
                // that guard. Private block state cannot become a call port.
                if (incoming.Keys.Any(i => body[i - 1].Type.StartsWith("locals.", StringComparison.Ordinal) ||
                    !root.Guards.AsSpan().StartsWith(body[i - 1].Guards.AsSpan()))) continue;
                candidates.Add(new(root.Id, [.. nodes.Order()], [.. incoming.Keys.Order()]));

                void Include(int input)
                {
                    if (--budget < 0) return;
                    int used = incoming.GetValueOrDefault(input) + 1;
                    var value = body[input - 1];
                    // Reserve room for every possible incoming parameter. In a
                    // long chain, filling all slots first rules out its own cut.
                    if (used == uses[input] && nodes.Count + pending.Count < MaxSteps - MaxParameters &&
                        Movable(value) && value.Guards.AsSpan().StartsWith(root.Guards.AsSpan()))
                    {
                        incoming.Remove(input);
                        pending.Push(input);
                    }
                    else incoming[input] = used;
                }
            }

            static bool Movable(Activity a) => a.Form != Form.Argument && a.After.IsEmpty &&
                a.Name is not ("BlockResult" or "IterationResult") && !a.Type.StartsWith("locals.", StringComparison.Ordinal) &&
                !a.Name.StartsWith("BlockField.", StringComparison.Ordinal);

            var moved = new bool[body.Length + 1];
            var selected = new Dictionary<int, LoopPart>();
            int remaining = body.Length;
            foreach (var part in candidates.OrderByDescending(p => p.Nodes.Length))
            {
                if (part.Nodes.Any(i => moved[i])) continue;
                selected.Add(part.Root, part);
                foreach (int i in part.Nodes) moved[i] = true;
                remaining -= part.Nodes.Length - 1;
                if (remaining <= MaxSteps) break;
            }
            if (remaining > MaxSteps)
                return PartitionRegions(name, body, result, sites, spans, parameters, frozen: false);

            var plans = ImmutableArray.CreateBuilder<NamedPlan>();
            var outer = ImmutableArray.CreateBuilder<Activity>();
            var mapped = new int[body.Length + 1];
            var origins = sites == null ? null : new TextSpan[remaining];
            foreach (var a in body)
            {
                if (selected.TryGetValue(a.Id, out var part))
                {
                    string target = name + ".Part.P" + a.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var inner = ImmutableArray.CreateBuilder<Activity>();
                    var local = new Dictionary<int, int>();
                    var innerOrigins = sites == null ? null : new TextSpan[part.Arguments.Length + part.Nodes.Length];
                    foreach (int id in part.Arguments)
                    {
                        local.Add(id, inner.Count + 1);
                        inner.Add(new(inner.Count + 1, Form.Argument, "Parameter", body[id - 1].Type, [], [], [], Literal: inner.Count));
                    }
                    foreach (int id in part.Nodes)
                    {
                        if (innerOrigins != null) innerOrigins[inner.Count] = spans![id - parameters - 1];
                        local.Add(id, inner.Count + 1);
                        inner.Add(Remap(body[id - 1], inner.Count + 1, i => local[i], a.Guards.Length));
                    }
                    var plan = Plan.Create(inner.ToImmutable(), inner.Count);
                    plans.Add(new(target, plan));
                    sites?.RememberPart(plan, innerOrigins!);
                    mapped[a.Id] = outer.Count + 1;
                    outer.Add(new(outer.Count + 1, Form.Apply, "call." + target, a.Type,
                        [.. part.Arguments.Select(i => mapped[i])],
                        [.. a.Guards.Select(g => Math.Sign(g) * mapped[Math.Abs(g)])], []));
                }
                else if (!moved[a.Id])
                {
                    if (origins != null && a.Form != Form.Argument)
                        origins[outer.Count] = spans![a.Id - parameters - 1];
                    mapped[a.Id] = outer.Count + 1;
                    outer.Add(Remap(a, outer.Count + 1, i => mapped[i], 0));
                }
            }
            var step = Plan.Create(outer.ToImmutable(), mapped[result]);
            plans.Add(new(name, step));
            sites?.RememberPart(step, origins!);
            return plans.ToImmutable();

            static Activity Remap(Activity a, int id, Func<int, int> map, int prefix) => a with
            {
                Id = id, Inputs = [.. a.Inputs.Select(map)], After = [.. a.After.Select(map)],
                Guards = [.. a.Guards.Skip(prefix).Select(g => Math.Sign(g) * map(Math.Abs(g)))]
            };
        }
    }
}
