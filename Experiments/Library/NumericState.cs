// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // ScalarPlan already checked the exact field types, projections, calls and
    // terminal step. Only private products of numeric leaves belong here.
    private static bool NumericStateOperation(Activity a, Plan body, bool byteIteration)
    {
        if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            return NumericState(body.Steps[a.Inputs[0] - 1].Activity.Type);
        if (a.Name == "BlockResult")
            return NumericState(body.Steps[a.Inputs[1] - 1].Activity.Type);
        return NumericState(a.Type) && (a.Name is "BlockState" or "Parameter" ||
            a.Name.StartsWith("Iterate.", StringComparison.Ordinal) || Iteration.IsRange(a.Name) ||
            byteIteration && a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal));
    }

    private static bool NumericState(string type) =>
        type.StartsWith("locals.", StringComparison.Ordinal) &&
        type[7..].Split('.').All(t => t is "int" or "long" or "bool" || Integral.Extended(t));

    private sealed partial class Schedule
    {
        private readonly record struct Cell(int Value, int Status);
        private sealed record Field(int Index, Cell Current, Cell Staged);
        private sealed record State(Dictionary<int, Cell> ByIndex, Field[] Fields);

        // Reserve outside the schedule's activity/ready pairs. The final
        // compacting pass assigns dense target locals only to used slots.
        private int StateBase => inputs.Length + 2 * (ExpansionLimit + 1);
        private int stateSlots;
        private readonly Dictionary<int, State> states = [];
        private int? deferredStatus;

        private int NewLocal()
        {
            if (stateSlots >= 4 * ExpansionLimit)
                throw new InvalidDataException("GV3011: numeric state exceeds the local storage budget.");
            return StateBase + stateSlots++;
        }

        private Cell NewCell() => new(NewLocal(), NewLocal());

        private static int Index(Activity a) => int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);

        // A specialized slot can be a call cloned from a nested loop.
        // Analyze the original lexical caller where all uses are visible.
        private readonly Dictionary<int, (Plan Owner, int Slot)> nestedState = [];

        private State? BindState(Activity call, LoopSite site)
        {
            if (!NumericState(call.Type)) return null;
            if (states.TryGetValue(call.Id, out var stored)) return stored;
            var (owner, slot) = nestedState.TryGetValue(call.Id, out var source) ? source : (plan.Body, call.Id);
            var fields = plan.RequiredLoopFields(owner, slot)
                .Select(i => new Field(i, NewCell(), NewCell())).ToArray();
            var state = new State(fields.ToDictionary(f => f.Index, f => f.Current), fields);
            states.Add(call.Id, state);
            states.Add(site.Map[1], state);
            return state;
        }

        private void Transfer(Cell source, Cell target)
        {
            Get(source.Value); Set(target.Value);
            Get(source.Status); Set(target.Status);
        }

        private Cell StateField(int id, int index) =>
            states.TryGetValue(id, out var state) && state.ByIndex.TryGetValue(index, out var field)
                ? field : throw new InvalidDataException("GV3010: cannot identify the producer of a loop field.");

        private void ReadState(Activity read, Path path, int target)
        {
            int parent = read.Inputs[0], index = Index(read);
            Demand(parent, path, new Projection(index));
            if (At(parent).Name == "BlockState")
            {
                int input = At(parent).Inputs[index];
                Demand(input, path);
                Get(slots[input]); Set(target);
                return;
            }
            var field = StateField(parent, index);
            Get(field.Status); If();
            if (deferredStatus is int status)
            {
                Get(field.Status); Set(status); Emit(Op.AbortField);
            }
            else
            {
                for (int code = 1; code <= 4; code++)
                {
                    Get(field.Status); Literal(code); Emit(Op.Eq); FailIf(code);
                }
                Exit(5);
            }
            End();
            Get(field.Value); Set(target);
        }

        // The iteration itself has already paid its guards, stop condition
        // and mandatory predecessors. A *field* can remain unobserved through
        // many visits, be overwritten, or be demanded in a different order.
        // Save its first failure privately. No effects, extra loops or host
        // failures are permitted here. All reads see the previous snapshot.
        private void Stage(State state, int producer, Path path, bool initial)
        {
            var tuple = At(producer);
            foreach (var field in state.Fields)
            {
                var target = initial ? field.Current : field.Staged;
                if (tuple.Name != "BlockState")
                {
                    Transfer(StateField(producer, field.Index), target);
                    continue;
                }
                int input = tuple.Inputs[field.Index];
                Literal(0); Set(target.Status);
                if (direct[input] && At(input).Guards.IsEmpty || path.Ready.Contains(input))
                {
                    Get(slots[input]); Set(target.Value);
                    continue;
                }
                var attempt = path.Fork();
                Literal(0); Set(target.Value);
                Emit(Op.BeginField);
                deferredStatus = target.Status;
                Demand(input, attempt);
                deferredStatus = null;
                Get(slots[input]); Set(target.Value);
                Emit(Op.EndField);
                // The field can have failed partway through the evaluation.
                // Only the runtime ready flags justify reusing those producers.
                path.Possible.UnionWith(attempt.Possible);
            }
        }
    }
}
