// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Monad.Computation;

namespace Monad.MapExecution;

public static partial class ScalarRunner
{
    internal static ScalarReplay MeasureLoops(ScalarPlan program, object input, LoopMeasurement measurement,
        bool checkAll) => Observe(program, input, checkAll, session: new(default, null)
            { Loops = measurement, IsRecording = true });

    // A verified iteration step receives state, current item, then
    // references to the same enclosing memo cells for every cursor visit.
    // The plan may be shared. Only its immutable slot classification is.
    private sealed class LoopShape
    {
        internal readonly int[] Cells;
        internal readonly int Count;

        internal LoopShape(Plan step)
        {
            Cells = new int[step.Steps.Length + 1];
            Span<bool> stable = stackalloc bool[Cells.Length];
            stable.Clear();
            foreach (var row in step.Steps)
            {
                var a = row.Activity;
                if (a.Effect != Effect.Pure || a.Type is not ("int" or "long" or "bool")) continue;
                if (a.Form == Form.Constant || a.Form == Form.Argument && a.Id > 2)
                {
                    stable[a.Id] = true;
                    continue;
                }

                // Prove only the value on success. Control edges are paid
                // again before lookup. A catch can turn a varying predecessor
                // failure into data, so never propagate stability through it.
                if (a.Form != Form.Apply || a.Name is not ("Copy" or "Add" or "Sub" or "Mul" or "Div" or
                    "Mod" or "Widen" or "Narrow" or "Nonzero" or "Const64" or "Flag" or "Truth" or "Not" or
                    "Same" or "Different" or "Less" or "Greater" or "AtMost" or "AtLeast" or "BitNot" or
                    "BitAnd" or "BitOr" or "BitXor" or "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight"))
                    continue;
                bool fixedInputs = true;
                foreach (int id in a.Inputs) fixedInputs &= stable[id];
                stable[a.Id] = fixedInputs;
                if (fixedInputs && a.Name != "Copy") Cells[a.Id] = ++Count;
            }
        }
    }

    private static readonly ConditionalWeakTable<Plan, LoopShape> loopShapes = new();

    private static LoopShape Shape(Plan step) => loopShapes.GetValue(step, static plan => new(plan));

    private sealed class LoopValues(LoopShape shape, LoopCounts? counts, SharedPrimitive?[]? shared)
    {
        private object?[]? saved;

        internal static LoopValues? Open(Plan step, int callerSlot, IterationSession session)
        {
            var shape = Shape(step);
            var counts = session.Loops?.Open(callerSlot, shape.Cells);
            return shape.Count == 0 && counts == null ? null : new(shape, counts, (session as PairSession)?.Matches(callerSlot));
        }

        internal void Visit()
        {
            if (counts != null) counts.Visits++;
        }

        internal object Apply(Activity a, object x, object? y, object? z, IterationSession? session, bool proven, Plan? owner)
        {
            int cell = shape.Cells[a.Id];
            if (cell != 0 && saved?[cell] is { } prior)
            {
                if (counts != null) counts.Hits[a.Id]++;
                return prior;
            }
            object value;
            if (shared?[a.Id] is { } common && session is PairSession pair && y != null)
                value = common.Apply(a, x, y, pair, counts);
            else
            {
                if (counts != null) counts.Executions[a.Id]++;
                value = Primitive(a, x, y, z, session, proven, owner);
            }
            if (cell != 0 && counts?.Baseline != true)
                (saved ??= new object?[shape.Count + 1])[cell] = value;
            return value;
        }
    }
}

// Internal differential observations. No event payloads, plan references or
// caller values escape the invocation. A baseline executes every demand.
internal sealed class LoopMeasurement(bool baseline)
{
    internal PrimitiveCounts? Parent { get; set; }
    internal Dictionary<int, LoopCounts> ByCaller { get; } = [];

    internal LoopCounts Open(int callerSlot, int[] cells)
    {
        var row = new LoopCounts(baseline, cells);
        ByCaller.Add(callerSlot, row);
        return row;
    }
}

internal class PrimitiveCounts(int length)
{
    internal int[] Executions { get; } = new int[length];
    internal int[] Hits { get; } = new int[length];
    // Subset of Hits satisfied directly by a sibling's successful computation.
    internal int[] PairHits { get; } = new int[length];
}

internal sealed class LoopCounts(bool baseline, int[] cells) : PrimitiveCounts(cells.Length)
{
    internal bool Baseline => baseline;
    internal int Visits;
    internal bool Eligible(int slot) => cells[slot] != 0;
}
