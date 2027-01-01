// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Give.Offline;

internal sealed partial class ConsoleC
{
    private readonly HashSet<int> recordings = [];

    private sealed record Slice(HashSet<int> Needed, Dictionary<int, Value> Captured, int[] Reads);

    // Start with successful visit roots. Follow only operations that must
    // have succeeded to reach that outcome. A selected arm, guard, recovered
    // failure or argument to a helper may never have been evaluated.
    private static HashSet<int> Successful(Plan plan)
    {
        var required = plan.Roots.ToHashSet();
        foreach (var slot in plan.Steps.Reverse())
        {
            var a = slot.Activity;
            if (!required.Contains(a.Id)) continue;
            if (slot.Previous is int previous) required.Add(previous);
            foreach (int prior in slot.Predecessors.AsSpan()) required.Add(prior);
            if (!a.Guards.IsEmpty) continue;
            required.UnionWith(a.After);
            if (a.Form == Form.Select) required.Add(a.Inputs[0]);
            else if (a.Name is "BlockResult" or "Copy" or "Truth" or "Flag" or "Not" or
                     "Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different" or
                     "ParseInt" or "Length" or "CodePointCount" or "Require")
                required.UnionWith(a.Inputs);
        }
        return required;
    }

    // Delay only the producers of state fields. When a stop decision
    // already required converting a line, keep the scalar at the cut rather
    // than retaining the entire input. A root write has already returned 0.
    // Delayed code can neither repeat a host operation nor acquire a new one.
    private Slice Delay(EntrySummary step, int[] updates, int id)
    {
        if (step.Dependencies.Any(d => !d.Requirements.IsEmpty))
            throw Unsupported("an effectful helper in a delayed state update");
        var required = Successful(step.Plan);
        var needed = updates.ToHashSet();
        var settled = new Dictionary<int, Value>();
        var reads = new List<int>();
        foreach (var slot in step.Plan.Steps.Reverse())
        {
            var a = slot.Activity;
            if (!needed.Contains(a.Id)) continue;
            bool host = a.Name.StartsWith("host.", StringComparison.Ordinal);
            bool converted = a.Name is "ParseInt" or "Length" or "CodePointCount" &&
                a.Inputs is [int line] && a.Guards.IsEmpty && required.Contains(a.Id) &&
                step.Plan.Steps[line - 1].Activity.Name.StartsWith("host.", StringComparison.Ordinal);
            if (host || converted)
            {
                if (!required.Contains(a.Id)) throw Unsupported("an unsettled loop operation");
                bool write = host && a.Name[(a.Name.LastIndexOf('.') + 1)..] is "Write" or "WriteLine";
                if (!write) reads.Add(a.Id);
                settled.Add(a.Id, new Value(id, a.Type, true)
                {
                    Data = write ? "0" : $"input_{id}->v{a.Id}"
                });
                continue;
            }
            if (a.Effect != Effect.Pure) throw Unsupported("this ordered loop operation");
            needed.UnionWith(a.Inputs);
            foreach (int guard in a.Guards) needed.Add(Math.Abs(guard));
            needed.UnionWith(a.After);
            if (slot.Previous is int previous) needed.Add(previous);
            foreach (int prior in slot.Predecessors.AsSpan()) needed.Add(prior);
        }
        if (reads.Count > 0)
        {
            recordings.Add(id);
            Line("typedef struct {");
            foreach (int slot in reads) Statement($"{Storage(settled[slot].Type)} v{slot};");
            Line($"}} Input_{id};");
            Line($"static Input_{id} *inputs_{id}, *input_{id};");
            Line($"static size_t count_{id}, capacity_{id};");
        }
        return new(needed, settled, [..reads]);
    }

    private void EmitInputCapture(int id, int[] reads, Value[] control)
    {
        Line($"static void free_inputs_{id}(void) {{");
        foreach (int slot in reads)
            if (control[slot].OwnsText)
                Statement($"for (size_t i = 0; i < count_{id}; ++i) drop(&inputs_{id}[i].v{slot});");
        Statement($"free(inputs_{id});");
        Statement($"inputs_{id} = input_{id} = NULL;");
        Statement($"count_{id} = capacity_{id} = 0;");
        Line("}");
        Line($$"""
            static bool save_inputs_{{id}}(void) {
                if (count_{{id}} == capacity_{{id}}) {
                    if (capacity_{{id}} > SIZE_MAX / 2 / sizeof(Input_{{id}})) return false;
                    size_t cap = capacity_{{id}} ? capacity_{{id}} * 2 : 16;
                    Input_{{id}} *data = realloc(inputs_{{id}}, cap * sizeof *data);
                    if (!data) return false;
                    inputs_{{id}} = data;
                    capacity_{{id}} = cap;
                }
            """);
        foreach (int slot in reads)
            Statement($"inputs_{id}[count_{id}].v{slot} = {control[slot].Assign};");
        Statement($"++count_{id};");
        Statement("return true;");
        Line("}");
    }
}
