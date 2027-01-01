// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad;

/// <summary>Independent, source-free checks of plan visibility, completion and stream specialization.</summary>
public static class PlanAdversaryTests
{
    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        int visibility = Visibility(stress ? 32 : 16);
        DeepScopes();
        int permissions = Histories(stress ? 6 : 4);
        ClaimLimits();
        int streams = Streams();
        Console.WriteLine($"PASS plan adversary, {visibility} visibility cases, {permissions} permission cases, {streams} stream bodies");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void CheckPlan(ImmutableArray<Activity> nodes, int result, bool valid, string context)
    {
        try { Plan.Create(nodes, result); }
        catch (InvalidDataException) when (!valid) { return; }
        catch (InvalidDataException ex) { throw new InvalidOperationException($"Rejected {context}", ex); }
        Require(valid, $"Accepted {context}");
    }

    // Number the predicates of a full binary tree in heap order. Each bit represents
    // one complete run. A value must be available on every path that demands it.
    // This oracle uses no guard-prefix comparison or verifier implementation.
    private static int Visibility(int leaves)
    {
        var paths = new uint[2 * leaves];
        for (int leaf = leaves; leaf < 2 * leaves; leaf++)
            for (int at = leaf; at > 0; at /= 2)
                paths[at] |= 1u << (leaf - leaves);

        var nodes = ImmutableArray.CreateBuilder<Activity>();
        for (int id = 1; id < leaves; id++)
        {
            ImmutableArray<int> scope = id == 1 ? [] :
                nodes[id / 2 - 1].Guards.Add(id % 2 == 0 ? id / 2 : -(id / 2));
            nodes.Add(new(id, Form.Apply, "host.Predicate", "int", [], scope, []));
        }

        var tree = nodes.ToImmutable();
        int count = 0;
        foreach (var consumer in tree)
        foreach (var producer in tree)
        {
            int c = consumer.Id, p = producer.Id;
            var use = new Activity(leaves, Form.Apply, "Use", "int", [p], consumer.Guards, []);
            var select = use with { Form = Form.Select, Name = "Select" };
            void Probe(Activity node, int demanded, string role)
            {
                bool visible = (paths[demanded] & ~paths[p]) == 0;
                CheckPlan(tree.Add(node), 1, visible, $"{role} from {p} in scope {c}");
                count++;
            }

            Probe(use, c, "operand");
            Probe(select with { Inputs = [p, 1, 1] }, c, "condition");
            Probe(select with { Inputs = [c, p, 1] }, 2 * c, "true arm");
            Probe(select with { Inputs = [c, 1, p] }, 2 * c + 1, "false arm");
            foreach (int guard in new[] { p, -p })
                Probe(use with { Inputs = [], Guards = consumer.Guards.Add(guard) }, c, $"guard {guard}");

            // After may require a skipped sibling without reading its absent value.
            CheckPlan(tree.Add(use with { Inputs = [], After = [p] }), 1, true, $"After {p} in scope {c}");
            count++;
        }
        return count;
    }

    private static void DeepScopes()
    {
        var nodes = ImmutableArray.CreateBuilder<Activity>();
        ImmutableArray<int> scope = [];
        for (int id = 1; id <= 256; id++)
        {
            nodes.Add(new(id, Form.Apply, "host.Test", "int", [], scope, []));
            scope = scope.Add(id % 2 == 0 ? id : -id);
        }
        var tree = nodes.ToImmutable();
        CheckPlan(tree, 1, true, "maximum nested path");
        CheckPlan(tree, 256, false, "guarded result");
        foreach (int index in new[] { 0, 126, 127, 253 })
        {
            var changed = tree[^1].Guards.SetItem(index, -tree[^1].Guards[index]);
            CheckPlan(tree.SetItem(255, tree[^1] with { Guards = changed }), 1, false, $"flipped ancestor {index + 1}");
        }
        foreach (int guard in new[] { 0, 256, -256, int.MinValue, int.MaxValue })
            CheckPlan(tree.SetItem(255, tree[^1] with { Guards = [guard] }), 1, false, $"invalid guard {guard}");
    }

    private static Activity Ordered(int id, string resource, params string[] groups) =>
        new(id, Form.Apply, "host.Visit", "int", [1], [], [], Effect.Ordered, resource)
            { Groups = groups.Length == 0 ? default : [.. groups] };

    private static Activity Input => new(1, Form.Argument, "input", "int", [], [], [], Literal: 0);

    private static int Histories(int length)
    {
        Activity[] choices = [
            Ordered(0, "pair", "left"), Ordered(0, "pair", "right"), Ordered(0, "pair", "right", "left"),
            Ordered(0, "Pair", "left"), Ordered(0, "terminal"),
            new(0, Form.Apply, "host.Lookup", "int", [1], [], [], Effect.Read)
        ];
        int cases = 1;
        for (int i = 0; i < length; i++) cases *= choices.Length;
        int checkedPlans = 0;
        for (int code = 0; code < cases; code++)
        {
            int digits = code;
            var nodes = ImmutableArray.CreateBuilder<Activity>();
            nodes.Add(Input);
            for (int i = 0; i < length; i++)
            {
                // Opposite guards cannot erase a conflict. A join through a skipped
                // middle operation must still connect both earlier permission chains.
                nodes.Add(choices[digits % choices.Length] with
                {
                    Id = i + 2, Guards = i == 1 ? [-1] : i == 2 ? [1] : [],
                    After = i == 3 ? [2] : []
                });
                digits /= choices.Length;
            }
            var history = nodes.ToImmutable();
            foreach (var result in history.Where(a => a.Guards.IsEmpty))
            {
                CheckHistory(history, result.Id, $"history {code}/{length} returning {result.Id}");
                checkedPlans++;
            }
        }
        return checkedPlans;
    }

    // Project the entire history onto each claim. Adjacent visits on each
    // projection are precisely the required direct edges. A visit can be both
    // an intermediate on one projection and the final root on another.
    private static void CheckHistory(ImmutableArray<Activity> nodes, int result, string label)
    {
        var plan = Plan.Create(nodes, result);
        var lanes = nodes.Where(a => a.Effect == Effect.Ordered)
            .SelectMany(a => (a.Groups.IsDefault ? ImmutableArray.Create("") : a.Groups)
                .Select(group => (a.Resource, group, a.Id)))
            .GroupBy(item => (item.Resource, item.group));
        var tails = new SortedSet<int>();
        var previous = new SortedSet<int>[nodes.Length + 1];
        foreach (var lane in lanes)
        {
            var visits = lane.Select(item => item.Id).ToArray();
            tails.Add(visits[^1]);
            for (int i = 1; i < visits.Length; i++)
                (previous[visits[i]] ??= []).Add(visits[i - 1]);
        }
        tails.Remove(result);
        Require(plan.Result == result && plan.Roots.SequenceEqual(tails.Prepend(result)), $"Roots in {label}");
        Require(plan.Steps.Length == nodes.Length, $"Missing occurrences in {label}");
        foreach (var a in nodes)
        {
            var step = plan.Steps[a.Id - 1];
            bool valid = a.Groups.IsDefault
                ? step.Predecessors.IsDefault && step.Previous == previous[a.Id]?.Single()
                : step.Previous is null && !step.Predecessors.IsDefault &&
                  step.Predecessors.SequenceEqual(previous[a.Id] ?? []);
            var kept = step.Activity;
            Require(valid && kept.Id == a.Id && kept.Resource == a.Resource &&
                kept.Groups.IsDefault == a.Groups.IsDefault && kept.Groups.AsSpan().SequenceEqual(a.Groups.AsSpan()) &&
                kept.Guards.SequenceEqual(a.Guards) && kept.After.SequenceEqual(a.After),
                $"Permission mismatch at slot {a.Id} in {label}");
        }
    }

    private static void ClaimLimits()
    {
        var names = Enumerable.Range(0, 16).Select(i => $"g{i}").ToArray();
        names[0] = new string('_', 200);
        names[1] = "G2";
        var nodes = ImmutableArray.CreateBuilder<Activity>();
        nodes.Add(Input);
        for (int i = 0; i < names.Length; i++) nodes.Add(Ordered(i + 2, "r", names[i]));
        nodes.Add(Ordered(18, "r", names.Reverse().ToArray()));
        nodes.Add(Ordered(19, "r", names));
        CheckHistory(nodes.ToImmutable(), 19, "sixteen-way join followed by a shared tail");

        CheckHistory([Input, .. Enumerable.Range(2, 255).Select(id => Ordered(id, "r", $"g{id}"))],
            1, "maximum distinct completion roots");

        var grouped = Ordered(2, "r", "a");
        foreach (ImmutableArray<string> groups in new ImmutableArray<string>[]
            { [], [""], ["a", "a"], ["0"], ["a.b"], ["é"], ["a\n"], [names[0] + "_"], [.. names, "extra"] })
            CheckPlan([Input, grouped with { Groups = groups }], 1, false, $"invalid group list [{string.Join(',', groups)}]");
        CheckPlan([Input, grouped with { Resource = "r.r" }], 1, false, "invalid grouped receiver");
        CheckPlan([Input, grouped, Ordered(3, "r")], 1, false, "grouped then ungrouped");
        CheckPlan([Input, Ordered(2, "r"), grouped with { Id = 3 }], 1, false, "ungrouped then grouped");
        CheckPlan([Input, grouped with { Effect = Effect.Read, Resource = null }], 1, false, "read with groups");
    }

    // Place the two literals anywhere before Tag. The remaining two slots
    // must be Project followed by Decide. A literal can be guarded only when
    // its decision already exists. Count rejected bodies only after Plan.Create.
    private static int Streams()
    {
        int total = 0, accepted = 0;
        for (int yes = 2; yes <= 5; yes++)
        for (int no = 2; no <= 5; no++)
        {
            if (yes == no) continue;
            int[] ordered = [.. Enumerable.Range(2, 4).Except([yes, no])];
            int project = ordered[0], decide = ordered[1];
            for (int mask = 0; mask < 4; mask++)
            {
                bool guardYes = (mask & 1) != 0, guardNo = (mask & 2) != 0;
                if (guardYes && yes < decide || guardNo && no < decide) continue;
                for (int on = -1; on <= 2; on++)
                for (int off = -1; off <= 2; off++)
                {
                    Activity[] body = new Activity[9];
                    body[0] = Input with { Type = "bytes" };
                    body[yes - 1] = new(yes, Form.Constant, "A", "int", [], guardYes ? [decide] : [], [], Literal: on);
                    body[no - 1] = new(no, Form.Constant, "B", "int", [], guardNo ? [-decide] : [], [], Literal: off);
                    body[project - 1] = new(project, Form.Apply, "host.Key", "bytes", [1], [], []);
                    body[decide - 1] = new(decide, Form.Apply, "host.Test", "int", [project], [], [], Effect.Ordered, "index");
                    body[5] = new(6, Form.Select, "tag", "int", [decide, yes, no], [], []);
                    body[6] = new(7, Form.Apply, "host.Map", "bytes", [1], [6], []);
                    body[7] = new(8, Form.Select, "payload", "bytes", [6, 7, project], [], []);
                    body[8] = new(9, Form.Apply, "host.Emit", "int", [6, 8], [], [], Effect.Ordered, "output");
                    var plan = Plan.Create([.. body], 9);
                    total++;

                    bool binary = on is 0 or 1 && off is 0 or 1 && on != off;
                    string label = $"stream slots {yes}/{no}, guards {mask}, literals {on}/{off}";
                    StreamPlan stream;
                    try { stream = StreamPlan.Create(plan); }
                    catch (InvalidDataException) when (!binary) { continue; }
                    catch (InvalidDataException ex) { throw new InvalidOperationException($"Rejected {label}", ex); }
                    Require(binary && stream.Project == project && stream.Decide == decide &&
                        stream.Tag == 6 && stream.Transform == 7 && stream.Payload == 8 && stream.Commit == 9,
                        $"Incorrect recognition of {label}");
                    foreach (int decision in new[] { int.MinValue, 0, 1 })
                    {
                        int tag = decision != 0 ? on : off;
                        bool transform = (decision != 0) ^ stream.Invert;
                        Require(transform == (tag == 1), $"Wrong transform demand for {label}");
                    }
                    accepted++;
                }
            }
        }
        Require(total == 352 && accepted == 44, "Incomplete stream permutation coverage");
        return total;
    }
}
