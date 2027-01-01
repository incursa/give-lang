// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        private int entryGate;

        // The unguarded result must first demand this single prerequisite.
        // IDs are topological, so neither its predicate nor any producer of
        // that predicate can depend on the gate or the steps following it.
        private void FindEntryGate()
        {
            if (DynamicChecks || !plan.Functions.IsEmpty || plan.Body.Roots.Length != 1 ||
                At(plan.Body.Result) is not { Guards.IsEmpty: true, After: [var gate] } ||
                At(gate) is not { Form: Form.Apply, Name: "Require", Guards.IsEmpty: true, After.IsEmpty: true,
                    Inputs: [var predicate, var value] } || predicate != value ||
                At(predicate) is not { Form: Form.Apply, Name: "Flag", Guards.IsEmpty: true }) return;

            // A value consumer would need the stored result. A competing
            // predecessor or serial chain must keep its own failure order.
            foreach (var a in activities)
                if (a.Effect != Effect.Pure || a.Inputs.Contains(gate) ||
                    a.Guards.Contains(gate) || a.Guards.Contains(-gate) ||
                    (!a.After.IsEmpty && (a.After.Length != 1 || a.After[0] != gate))) return;

            // Demand the original check once, before even a direct result.
            // Only its now-redundant edges change, in the private schedule.
            entryGate = gate;
            for (int i = gate; i < activities.Count; i++)
                if (activities[i].After is [var dependency] && dependency == gate)
                    activities[i] = activities[i] with { After = [] };
        }
    }
}
