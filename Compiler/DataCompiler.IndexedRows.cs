// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed record IndexedRow(int Receiver, string ArrayType, int Index, TextSpan Span, int Start, bool Indexed);

    private sealed partial class Analysis
    {
        private readonly Dictionary<Definition, Dictionary<int, IndexedRow>> indexedRows = [];

        // A projection can refer to a field of the indexed constructor
        // directly. Keep its bounds prerequisite, including when the only
        // consumer needs the nested constructor and none of its payload.
        private void ForwardRowFields(Definition step, Dictionary<int, IndexedRow> reads)
        {
            int n = step.Parameters.Length;
            var live = new bool[n + step.Steps.Count];
            Array.Fill(live, true);
            var rows = new Dictionary<int, int>();
            foreach (var (result, read) in reads)
            {
                Array.Clear(live, read.Start, result - read.Start + 1);
                rows.Add(result, result);
            }

            for (int i = 0; i < step.Steps.Count; i++)
            {
                var field = step.Steps[i];
                if (field is not { Op: "Field", Target: null, Literal: { } offset, Inputs: [var source] } ||
                    !rows.TryGetValue(source, out int slot) || field.Context.Required ||
                    field.Context.Start != field.Context.End) continue;
                var row = step.Steps[slot - n];
                if (!field.Context.Guards.AsSpan().SequenceEqual(row.Context.Guards.AsSpan())) continue;
                var fields = boundFields[row.Resource!];
                int index = 0;
                while (index < fields.Length && fields[index].Offset != offset) index++;
                if (index == fields.Length) continue;
                int input = row.Inputs[index];
                step.Steps[i] = field with
                {
                    Op = "Copy", Inputs = [input], Context = row.Context, Literal = null, Resource = null
                };
                // Follow a chain only while its constructors share the same
                // prerequisites. A separately gated child keeps its own path.
                if (field.Kind == TextKind.Record && step.Steps[input - n] is { Op: "Record" } nested &&
                    nested.Context == row.Context)
                {
                    rows.Add(n + i, input);
                    live[n + i] = false;
                }
            }

            // Budget only used columns in ProjectCaptures. Keep source work
            // for the ordinary dependency, constant and effect checks.
            Compact(step, live);
        }

        private sealed partial class Blocks
        {
            // Only a read from an immutable capture can be completed in the
            // caller. Keep the index computation in the original visit. Close
            // its guards with the same one-sided return joins as the payload.
            private int? ReturnIndex(BlockStep step, Value value)
            {
                if (function.Barrier != null || step.Destination.Barrier != null ||
                    !owner.indexedRows.TryGetValue(function, out var reads)) return null;
                int slot = value.Slot;
                var joins = new Stack<(Instruction Join, bool Left)>();
                IndexedRow? read;
                while (!reads.TryGetValue(slot, out read))
                {
                    if (slot < function.Parameters.Length ||
                        !padding.TryGetValue((value.Kind, value.Product), out var unused)) return null;
                    var op = function.Steps[slot - function.Parameters.Length];
                    if (op.Op != "Select" || op.Target != null || op.Context.Required ||
                        op.Context.Start != op.Context.End) return null;
                    bool left = op.Inputs[2] == unused.Slot;
                    if (!left && op.Inputs[1] != unused.Slot) return null;
                    joins.Push((op, left));
                    slot = op.Inputs[left ? 1 : 2];
                }
                if (!read.Indexed || read.Receiver < 2 || read.Receiver >= function.Parameters.Length) return null;
                var selected = new Value(read.Index, TextKind.Int);
                foreach (var (join, left) in joins)
                {
                    var zero = Unused(selected, join.Span);
                    selected = Select(join.Inputs[0], left ? selected : zero, left ? zero : selected, join.Span, join.Context);
                }
                step.ReturnedRow = read;
                return selected.Slot;
            }
        }
    }
}
