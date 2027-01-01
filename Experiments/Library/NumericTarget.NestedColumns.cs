// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // A record array stores each child column as a bytes cell of its
    // parent. Keep the fixed-width path for plans without these operations.
    private static bool NestedColumns(ScalarPlan plan)
    {
        static bool Nested(Plan body) => body.Steps.Any(s => s.Activity.Name is
            "ColumnAppend.bytes" or "ColumnSet.bytes" or "ColumnGet.bytes" or "ColumnCount.bytes");
        return plan.UsesColumns && (Nested(plan.Body) || plan.Functions.Values.Any(Nested));
    }

    // A raw byte reader can use a literal or the caller's stable span. A
    // typed column reader can use a verified literal or an immutable edit.
    // Follow projections back through their containers, including captures
    // in dormant steps. A bytes field is not necessarily a column itself.
    private sealed class NestedSources(ScalarPlan plan)
    {
        [Flags]
        private enum Storage { Literal = 0, Borrowed = 1, Edited = 2 }
        private readonly Dictionary<(string, int, int), Storage> known = [];
        private ILookup<string?, (string Caller, Activity Call)>? callers;

        internal bool CanRead(string name, int id, bool column) =>
            (Sources(name, id, 0) & (column ? Storage.Borrowed : Storage.Edited)) == 0;

        private Storage Sources(string name, int id, int depth)
        {
            if (known.TryGetValue((name, id, depth), out var result)) return result;
            CheckColumnStack();
            var body = name == "main" ? plan.Body : plan.Functions[name];
            var source = ColumnSource(id, i => body.Steps[i - 1].Activity);
            if (source.Form == Form.Select)
                result = Sources(name, source.Inputs[1], depth) | Sources(name, source.Inputs[2], depth);
            else if (source.Name == "ColumnGet.bytes")
                result = Sources(name, source.Inputs[0], depth + 1);
            else if (source.Name is "ColumnAppend.bytes" or "ColumnSet.bytes" && depth > 0)
                result = Sources(name, source.Inputs[0], depth) | Sources(name, source.Inputs[^1], depth - 1);
            else if (source.Form == Form.Argument && name != "main" && source.Id > 2)
            {
                callers ??= ColumnCallers(plan);
                foreach (var (caller, call) in callers[name])
                    result |= Sources(caller, call.Inputs[source.Id - 1], depth);
            }
            else if (source.Form == Form.Argument) result = Storage.Borrowed;
            else if (source.Bytes == null && depth == 0) result = Storage.Edited;
            return known[(name, id, depth)] = result;
        }
    }

    private static void CheckColumnStack()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new InvalidDataException("GV3011: nested column lowering exceeds the available compiler stack.");
    }

    private sealed partial class Schedule
    {
        // Handles exist only in the generated method. Positive values name a
        // specialized literal or immutable edit. Negative values name cells
        // inside a verified literal. Zero denotes the caller's span. A choice
        // or projection keeps the handle without copying the selected child.
        private sealed class ColumnGraph
        {
            internal readonly Dictionary<int, int[]> Choices = [];
            internal readonly Dictionary<int, (string Port, int Rows, int Bytes)> Edits = [];
            internal readonly Dictionary<int, int[]> Children = [];
            internal readonly List<ByteConstant> Literals = [];
            internal long LiteralBytes;
        }

        private readonly ColumnGraph? graph = NestedColumns(plan) ? new() : null;

        private ByteConstant? ColumnLiteral(int handle) =>
            handle < 0 ? graph!.Literals[~handle] : At(handle).Bytes;

        // BindStep has already replaced captured parameters with the
        // corresponding outer slots. Only identities may be skipped here.
        // Demand still pays for every guard, predicate and prerequisite.
        private int[] Choices(int id)
        {
            var source = ColumnSource(id, At);
            if (graph!.Choices.TryGetValue(source.Id, out var known)) return known;
            CheckColumnStack();
            if (SpanInput && source.Form == Form.Argument) return graph.Choices[source.Id] = [0];
            if (source.Form == Form.Select)
                return graph.Choices[source.Id] = [.. Choices(source.Inputs[1])
                    .Union(Choices(source.Inputs[2])).Order()];
            if (source.Bytes == null && !graph.Edits.ContainsKey(source.Id))
                throw new InvalidDataException($"GV3010: unresolved private column at slot {source.Id}.");
            return graph.Choices[source.Id] = [source.Id];
        }

        private void WithColumn(int id, Action<int> use) => DispatchColumn(slots[id], Choices(id), use);

        // Resolve the already selected handle. No unselected row is read.
        // Include every emitted split in the ordinary control-flow budget.
        private void DispatchColumn(int slot, int[] choices, Action<int> use)
        {
            if (choices.Length == 0) { Exit(5); return; } // Only failed producers.
            Split(0, choices.Length);
            void Split(int start, int end)
            {
                CheckColumnStack();
                if (end - start == 1) { use(choices[start]); return; }
                Count();
                int middle = start + (end - start) / 2;
                Get(slot); Literal(choices[middle]); Emit(Op.Lt); If();
                Split(start, middle);
                Else();
                Split(middle, end);
                End();
            }
        }

        private void ColumnBytes(int handle)
        {
            if (handle == 0) Get(0);
            else if (ColumnLiteral(handle) is { } literal) Literal(literal.Length);
            else Get(graph!.Edits[handle].Bytes);
        }

        private void ColumnRows(int handle, string port)
        {
            if (ColumnLiteral(handle) is { } literal) Literal(ColumnLength(literal, port));
            else Get(graph!.Edits[handle].Rows);
        }

        private bool ValidColumn(int handle, string port) => ColumnLiteral(handle) is { } literal
            ? ColumnLength(literal, port) >= 0 : graph!.Edits[handle].Port == port;

        private void LowerNestedColumn(Activity a, string operation, string port, int dst, int index)
        {
            bool append = operation == "ColumnAppend", edit = append || operation == "ColumnSet";
            var store = graph!;
            if (edit && !store.Edits.ContainsKey(a.Id))
                store.Edits.Add(a.Id, (port, NewLocal(), NewLocal()));
            HashSet<int>? children = operation == "ColumnGet" && port == "bytes" ? [] : null;
            visitChecks.Add(a.Id);
            WithColumn(a.Inputs[0], parent =>
            {
                // A malformed literal or wrong schema faults on the selected
                // operation, after all its arguments have been evaluated.
                if (!ValidColumn(parent, port)) { Exit(5); return; }
                if (operation == "ColumnCount") { ColumnRows(parent, port); Set(dst); return; }
                if (!append)
                {
                    ColumnRows(parent, port); Get(index); Emit(Op.UnsignedLte); FailIf(3);
                }
                if (!edit)
                {
                    ColumnRow(parent, port, index, dst, children);
                    return;
                }

                var result = store.Edits[a.Id];
                ColumnRows(parent, port);
                if (append) { Literal(1); Emit(Op.Add); }
                Set(result.Rows);
                if (port == "bytes")
                {
                    // A replacement releases exactly the old payload. Its
                    // four-byte length prefix stays in the canonical value.
                    if (!append)
                    {
                        HashSet<int> prior = [];
                        ColumnRow(parent, port, index, dst, prior);
                        DispatchColumn(dst, [.. prior.Order()], old => { ColumnBytes(old); Set(result.Bytes); });
                    }
                    WithColumn(a.Inputs[^1], item =>
                    {
                        ColumnBytes(parent);
                        if (append) { Literal(sizeof(int)); Emit(Op.Add); }
                        else { Get(result.Bytes); Emit(Op.Sub); }
                        ColumnBytes(item); Emit(Op.Add); Set(result.Bytes);
                    });
                }
                else
                {
                    ColumnBytes(parent);
                    if (append) { Literal(ColumnWidth(port)); Emit(Op.Add); }
                    Set(result.Bytes);
                }
                Get(result.Bytes); Literal(TextConstants.MaxBodyBytes); Emit(Op.Gt); FailIf(5);
                Literal(a.Id); Set(dst);
            });
            if (children != null) store.Choices[a.Id] = [.. children.Order()];
        }

        // Probe the newest matching edit first. The child and the prior
        // version are references to already evaluated operands. Replacing a
        // sibling cannot consume the earlier version or change its count.
        private void ColumnRow(int handle, string port, int index, int dst, HashSet<int>? children,
            bool fallback = false)
        {
            Count();
            if (ColumnLiteral(handle) is { } data)
            {
                int rows = ColumnLength(data, port);
                if (rows < 0) { Exit(5); return; }
                if (rows == 0) { Exit(3); return; }
                // A direct read already checked this exact extent. An edit
                // may have a longer extent than its original table.
                if (fallback) { Literal(rows); Get(index); Emit(Op.UnsignedLte); FailIf(3); }
                if (children == null) ReadCell(handle, data, port, rows, index, dst, null);
                else
                {
                    var ids = LiteralChildren(handle, data, rows);
                    children.UnionWith(ids);
                    Literal(ids[0]); Get(index); Emit(Op.Sub); Set(dst);
                }
                return;
            }
            var edit = At(handle);
            if (edit.Inputs.Length == 2)
            {
                ColumnRows(handle, port); Literal(1); Emit(Op.Sub);
            }
            else Get(slots[edit.Inputs[1]]);
            Get(index); Emit(Op.Eq); If();
            int value = edit.Inputs[^1];
            children?.UnionWith(Choices(value));
            Get(slots[value]); Set(dst);
            Else();
            WithColumn(edit.Inputs[0], prior =>
            {
                if (ValidColumn(prior, port)) ColumnRow(prior, port, index, dst, children, fallback: true);
                else Exit(5);
            });
            End();
        }

        // OwnedColumn.Count has validated the complete GIVECOL1 envelope,
        // including every length. Index the cells once. Their *contents* are
        // opaque until a consumer asks for a particular child schema.
        private int[] LiteralChildren(int handle, ByteConstant data, int rows)
        {
            var store = graph!;
            if (store.Children.TryGetValue(handle, out var ids)) return ids;
            if (rows > ExpansionLimit - store.Literals.Count)
                throw new InvalidDataException($"GV3011: nested column specialization exceeds {ExpansionLimit} cells.");
            store.LiteralBytes += data.Length;
            if (store.LiteralBytes > TextConstants.MaxPackageBytes)
                throw new InvalidDataException("GV3011: nested column literals exceed the compiler byte budget.");
            var bytes = data.ToArray();
            int at = ColumnHeader;
            ids = new int[rows];
            for (int row = 0; row < rows; row++)
            {
                int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));
                at += sizeof(int);
                var child = new ByteConstant(bytes.AsSpan(at, size));
                at += size;
                int id = ids[row] = ~store.Literals.Count;
                store.Literals.Add(child);
                external.Add(id, new(child));
            }
            return store.Children[handle] = ids;
        }
    }
}
