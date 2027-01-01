// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Offline;

internal sealed partial class ConsoleC
{
    private static bool IsState(string type) => type.StartsWith("locals.", StringComparison.Ordinal);

    // The stop expression runs on every visit. A field can first be requested
    // by that expression or by a later projection. Keep one value per column
    // and a separate copy of the pure update code. That copy can run while the
    // stop expression still has live temporaries for the current visit.
    private string? pending;
    private readonly HashSet<int> histories = [];

    private Loop ExpandState(EntrySummary step, Value[] inputs, int depth, bool range)
    {
        if (pending != null || inputs[0].Type is not ("int" or "text") ||
            inputs[1].Fields is not { } seed)
            throw Unsupported("this iteration source or state");
        var (updates, dependent, distance) = Updates(step.Plan);
        var state = Declare(inputs[1].Type, true);
        var index = Declare(inputs[0].Type == "text" ? "char" : "int", true);
        string visits = $"visits_{state.Id}", wait = $"pending_{state.Id}";
        Line($"static int64_t {visits};");
        Line($"static unsigned {wait};");
        var delayed = Delay(step, updates, state.Id);
        var prior = Declare(state.Type, true);
        if (dependent)
        {
            histories.Add(state.Id);
            prior.Fields = DeclareHistory(state.Id, seed);
        }
        else prior.Fields = seed.Select(s => DeclareColumn(s, state.Id)).ToArray();
        var item = Declare(index.Type, true);
        int start = values.Count;
        pending = wait;
        var change = Expand(step, [prior, item, ..inputs.Skip(2)], depth + 1, delayed);
        pending = null;
        var locals = values.Skip(start).ToArray();
        Line($"static void reset_{state.Id}(void) {{");
        Reset(locals);
        Line("}");
        if (dependent)
            state.Fields = EmitHistory(state.Id, item, seed, updates.Select(i => change[i]).ToArray(),
                inputs[0], range, distance);
        else
        {
            for (int i = 0; i < seed.Length; i++)
                EmitColumn(prior.Fields[i], seed[i], change[updates[i]], inputs[0], range, state.Id, item);
            state.Fields = prior.Fields.Select(field => new Value(field.Id, field.Type, true)
            {
                Demand = $"column_{field.Id}({visits})"
            }).ToArray();
        }
        start = values.Count;
        var control = Expand(step, [state, index, ..inputs.Skip(2)], depth + 1);
        if (recordings.Contains(state.Id))
            EmitInputCapture(state.Id, delayed.Reads, control);
        return new(state, index, control[step.Plan.Result],
            [..step.Plan.Roots.Select(i => control[i])], [..values.Skip(start)]);
    }

    private Value DeclareColumn(Value seed, int columnOwner)
    {
        int id = Declare(seed.Type, true).Id;
        Line($"static int64_t reached_{id};");
        Line($"static Fault held_{id};");
        Line($"static bool known_{id};");
        return new Value(id, seed.Type, true)
        {
            Demand = $"(known_{id} ? held_{id} : (pending_{columnOwner} = 1, success))"
        };
    }

    // A selected update may overwrite a previous failure. Walk backwards
    // until the update can finish without its predecessor, then run forwards.
    // A missing value suspends the expression before any branch, recovery or
    // subsequent operand can inspect it. Captures retain the caller's cache.
    // There is no stack frame or stored expression per visit.
    private void EmitColumn(Value field, Value seed, Value update, Value source, bool range,
        int owner, Value item)
    {
        int id = field.Id;
        Line($"static Fault column_{id}(int64_t goal) {{");
        Statement($"int64_t at = goal;");
        Statement($"while (reached_{id} < goal) {{");
        Statement("    Fault f;");
        Statement("    if (!at) {");
        Statement($"        f = {seed.Demand};");
        Store(seed);
        Statement("    } else {");
        Statement($"        reset_{owner}();");
        if (source.Type == "text")
        {
            Statement($"        f = symbol_at(&{item.Data}, &{source.Data}, (int32_t)(at - 1));");
            Statement("        if (f.first) return f;");
        }
        else
        {
            var first = range ? source.Data : "0";
            Statement($"        {item.Data} = (int32_t)((int64_t){first} + at - 1);");
        }
        if (recordings.Contains(owner)) Statement($"        input_{owner} = &inputs_{owner}[at - 1];");
        Statement($"        known_{id} = (reached_{id} == at - 1);");
        Statement($"        pending_{owner} = false;");
        Statement($"        f = {update.Demand};");
        Statement($"        if (pending_{owner}) {{ --at; continue; }}");
        Store(update);
        Statement("    }");
        Statement($"    held_{id} = f;");
        Statement($"    reached_{id} = at++;");
        Statement("}");
        Statement($"return held_{id};");
        Line("}");

        void Store(Value sourceValue)
        {
            if (field.OwnsText) Statement($"        drop(&{field.Data});");
            Statement($"        if (!f.first) {field.Data} = {sourceValue.Assign};");
        }
    }

    // Check every edge, including guards and ordering constraints. Only an
    // ordinary projection of the previous row may introduce a column read.
    // A controller may depend on as many independent columns as it wants.
    private static (int[] Update, bool Dependent, int Distance) Updates(Plan plan)
    {
        var result = plan.Steps[plan.Result - 1].Activity;
        if (result is not { Name: "BlockResult", Inputs: [_, var state] } ||
            plan.Steps[state - 1].Activity is not { Name: "BlockState" } tuple)
            throw Unsupported("this loop result");
        var reads = new ulong[plan.Steps.Length + 1];
        var strict = new bool[reads.Length];
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (Iteration.StepName(a.Name) != null)
                throw Unsupported("a nested loop in a delayed state update");
            if (a.Name.StartsWith("host.", StringComparison.Ordinal)) continue;
            bool projection = a.Inputs is [1] && a.Name.StartsWith("BlockField.", StringComparison.Ordinal);
            strict[a.Id] = a.After.IsEmpty && a.Guards.IsEmpty && step.Previous == null &&
                step.Predecessors.IsDefaultOrEmpty && NativeInteger(a.Type) &&
                (projection || a.Id == 2 || a.Form == Form.Constant ||
                 a.Name is ("Copy" or "Add" or "Sub" or "Mul" or "Div" or "Mod" or "CastChecked")
                 && a.Inputs.All(i => strict[i]));
            if (projection)
                reads[a.Id] = 1UL << int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);
            else
                foreach (int input in a.Inputs) Include(input);
            foreach (int guard in a.Guards) Include(Math.Abs(guard));
            foreach (int after in a.After) Include(after);
            if (step.Previous is int previous) Include(previous);
            foreach (int p in step.Predecessors.AsSpan()) Include(p);

            void Include(int input) => reads[a.Id] |= input == 1 ? ulong.MaxValue : reads[input];
        }
        var masks = tuple.Inputs.Select(i => reads[i]).ToArray();
        for (int i = 0; i < masks.Length; ++i)
            if ((masks[i] & ~(1UL << i)) != 0)
                return ([..tuple.Inputs], true, tuple.Inputs.All(i => strict[i]) ? FullPrefix(masks) : 0);
        return ([..tuple.Inputs], false, 0);
    }

    // Every strict operation demands each operand, even on a Give failure.
    // Compose those exact read sets backwards. If every possible final
    // projection needs the entire row k visits earlier, every preceding
    // row is also required. Stop the proof search after one field width.
    private static int FullPrefix(ulong[] reads)
    {
        ulong all = ulong.MaxValue >> (64 - reads.Length);
        var sets = (ulong[])reads.Clone();
        for (int distance = 1; distance <= reads.Length; ++distance)
        {
            if (sets.All(fields => fields == all)) return distance;
            for (int i = 0; i < sets.Length; i++)
            {
                ulong next = 0;
                for (ulong prior = sets[i]; prior != 0; prior &= prior - 1)
                    next |= reads[System.Numerics.BitOperations.TrailingZeroCount(prior)];
                sets[i] = next;
            }
        }
        return 0;
    }
}
