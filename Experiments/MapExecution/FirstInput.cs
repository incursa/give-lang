// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.MapExecution;

// A suspended loop may ask first for exactly one field of the previous
// visit. Follow only the first edge the evaluator must take. No arithmetic,
// comparison, lookup or choice gets evaluated along this path.
internal readonly record struct FirstInput(int Field, int Calls, long Visits)
{
    internal static ImmutableArray<FirstInput?> Analyze(Plan body, ImmutableArray<int> fields,
        IReadOnlyDictionary<string, Plan> definitions, int width)
    {
        var inputs = ImmutableArray.CreateBuilder<FirstInput?>(fields.Length);
        foreach (int slot in fields) inputs.Add(Trace(body, slot, definitions));
        // Compose through a full window once per loop plan. A field can
        // depend on a different field at every visit (for example a rotation).
        var next = inputs.MoveToImmutable();
        var window = ImmutableArray.CreateBuilder<FirstInput?>(fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            int field = i, calls = 0, left = width;
            long visits = 0;
            while (left > 0 && next[field] is { } input)
            {
                if (input.Visits > long.MaxValue - visits) break;
                calls += input.Calls;
                visits += input.Visits;
                // A mixed prefix needs the original order of both quotas.
                if (calls != 0 && visits != 0) break;
                field = input.Field;
                left--;
            }
            window.Add(left == 0 ? new(field, calls, visits) : null);
        }
        return window.MoveToImmutable();
    }

    private static FirstInput? Trace(Plan plan, int slot, IReadOnlyDictionary<string, Plan> definitions)
    {
        // Keeping the stacks explicit also bounds analysis of a large
        // dependency closure. Running out of evidence simply disables it.
        Stack<(Plan Owner, Activity Call)>? parents = null;
        Stack<int>? projections = null;
        Stack<(Plan Owner, int Seed, int Field, long Repeat)>? loops = null;
        int calls = 0;
        long visits = 0, repeat = 1;
        for (int left = 256; left > 0; left--)
        {
            var step = plan.Steps[slot - 1];
            var a = step.Activity;
            if (!LoopCheckpoints.IsPlain(step)) return null;
            if (a.Form == Form.Argument)
            {
                if (parents == null || !parents.TryPop(out var frame)) return null;
                plan = frame.Owner;
                slot = frame.Call.Inputs[slot - 1];
                continue;
            }
            if (a.Form == Form.Constant || a.Inputs.IsEmpty) return null;
            if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                if (visits != 0 || !definitions.TryGetValue(a.Name[5..], out var target) ||
                    target.Roots is not [var root] || root != target.Result) return null;
                (parents ??= new()).Push((plan, a));
                calls++;
                plan = target;
                slot = root;
                continue;
            }
            if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            {
                if (parents is { Count: > 0 } || projections is { Count: > 0 }) return null;
                int field = int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);
                if (a.Inputs is [1])
                {
                    if (loops == null || !loops.TryPop(out var loop)) return new(field, calls, visits);
                    // Repeating the same first edge reaches the corresponding
                    // seed. A rotation inside the nested loop needs more proof.
                    if (field != loop.Field) return null;
                    (plan, slot, repeat) = (loop.Owner, loop.Seed, loop.Repeat);
                    continue;
                }

                // Projecting a fixed inner traversal can require exactly the
                // same field on every visit before doing any arithmetic. Only
                // plain literal bounds and a lazy seed may precede that read.
                var producer = plan.Steps[a.Inputs[0] - 1];
                var call = producer.Activity;
                if (calls != 0 || !LoopCheckpoints.IsPlain(producer) || Iteration.StepName(call.Name) is not { } name ||
                    !definitions.TryGetValue(name, out var inner) ||
                    LoopCheckpoints.LiteralVisits(plan, call) is not long count) return null;
                var seed = plan.Steps[call.Inputs[1] - 1];
                if (!LoopCheckpoints.IsPlain(seed) || seed.Activity.Name != "BlockState") return null;
                var nested = LoopCheckpoints.Analyze(call, inner, definitions);
                if (nested.Fields.IsDefault || nested.Root != 0) return null;
                slot = seed.Activity.Inputs[field];
                if (count == 0) continue;
                if (count > (long.MaxValue - visits) / repeat) return null;
                (loops ??= new()).Push((plan, slot, field, repeat));
                repeat *= count;
                visits += repeat;
                plan = inner;
                slot = nested.Fields[field];
                continue;
            }
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
                (projections ??= new()).Push(int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture));
            else if (a.Name == "Record")
            {
                if (projections == null || !projections.TryPop(out int offset)) return null;
                int field = RecordLayout.Ports(a.Type).First().Layout.FieldAtOffset(offset);
                slot = a.Inputs[field];
                continue;
            }
            else if (a.Name != "Copy")
            {
                if (a.Form != Form.Select && a.Name is not ("Require" or "Flag" or "Truth" or
                    "Less" or "Same" or "Add" or "Sub" or "Mul" or "Div") &&
                    !ColumnOperation.TryParse(a.Name, out _, out _)) return null;
                projections?.Clear();
            }
            slot = a.Inputs[0];
        }
        return null;
    }
}
