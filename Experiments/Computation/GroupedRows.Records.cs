// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation;

public sealed partial class GroupedRows
{
    private sealed partial class Builder
    {
        // Record arrays store leaf columns, their length, then one completion
        // per nested record in postorder. Repeated uses of a type have separate
        // positions. Check the actual transport independently of the row type.
        private static int Children(RecordLayout row) =>
            row.Fields.Sum(f => f.Child == null ? 0 : 1 + Children(f.Child));

        private static int GatesFor(string port, RecordLayout row)
        {
            int count = Children(row);
            var storage = RecordLayout.Ports(port).First().Layout.Fields;
            if (storage.Length != row.Leaves.Length + 1 + count ||
                storage.Take(row.Leaves.Length).Any(f => f.Port != "bytes") ||
                storage.Skip(row.Leaves.Length).Any(f => f.Port != "int"))
                throw Reject("inconsistent record column layout");
            return count;
        }

        private int inputGates, resultGates;

        private IEnumerable<Term> Gates(string operation, int count)
        {
            for (int i = 0; i < count; i++) yield return Node(operation, i);
        }

        // Rebuild the logical tree of a single item from the exact leaf
        // expressions. The node budget and the record reader bound the walk.
        private Term Product(RecordLayout layout, Term[] leaves, Action<int, Term> child)
        {
            int index = 0;
            Term Build(RecordLayout row, int start)
            {
                var fields = new Term[row.Fields.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = row.Fields[i];
                    int at = start + field.Offset;
                    if (field.Child == null) fields[i] = leaves[at];
                    else
                    {
                        var value = Build(field.Child, at);
                        child(index++, value);
                        fields[i] = value;
                    }
                }
                return N("Record", fields);
            }
            return Build(layout, 0);
        }

        // A read may depend on a validated input child or on the prior
        // accumulator at this very key. A write must preserve the previous
        // completion at the same position before completing the replacement.
        private void AdmitReads(Term[] columns, Term key)
        {
            if (inputGates > 0)
            {
                var loads = Input!.Leaves.Select((_, i) => N("ColumnGet.int", Node("Source", i), Index)).ToArray();
                Product(Input, loads, (i, row) => proved.Add(N("ChildRead", Node("InputGate", i), row)));
            }
            if (resultGates > 0)
            {
                var loads = columns.Select(col => N("ColumnGet.int", col, key)).ToArray();
                Product(Result!, loads, (i, row) => proved.Add(N("ChildRead",
                    N("AtKey", Node("PriorGate", i), N("CountReplace", Size, key)), row)));
            }
        }

        private void CheckWrittenRow(Term next, Term[] values)
        {
            if (resultGates == 0)
            {
                proved.Add(N("RecordReady", N("Record", values)));
                return;
            }
            var item = Product(Result!, values, (i, row) =>
            {
                if (next.Args[values.Length + 1 + i] != N("ChildWrite", Node("PriorGate", i), row))
                    throw Reject("nested record completion differs from the stored fields");
            });
            proved.Add(N("RecordReady", item));
        }
    }
}
