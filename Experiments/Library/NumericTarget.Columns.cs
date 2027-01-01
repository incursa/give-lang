// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // Trace provenance only. Demand still evaluates every guard, prerequisite
    // and argument of the original operation, including these wrappers.
    private static Activity ColumnSource(int id, Func<int, Activity> at)
    {
        var source = at(id);
        while (source.Name is "Copy" or "Require")
            source = at(source.Inputs[^1]);
        return source;
    }

    private static ILookup<string?, (string Caller, Activity Call)> ColumnCallers(ScalarPlan plan) =>
        plan.Functions.Append(new("main", plan.Body))
            .SelectMany(pair => pair.Value.Steps.Select(row => (Caller: pair.Key, Call: row.Activity)))
            .ToLookup(edge => Iteration.StepName(edge.Call.Name));

    // BindStep maps each capture back to its actual operand. Check every
    // caller, including dormant ones. Intern literals by exact value once
    // per definition so joins and repeated calls only compare references.
    private sealed class ColumnOrigins(ScalarPlan plan)
    {
        private const int MaxEdits = 32;
        private readonly record struct Origin(ByteConstant Base, string? Port = null, int Depth = 0);
        private readonly Dictionary<ByteConstant, ByteConstant> literals = [];
        private readonly Dictionary<(string, int), Origin?> origins = [];
        private ILookup<string?, (string Caller, Activity Call)>? callers;

        private static bool Edit(string name, out string port) =>
            ColumnOperation.TryParse(name, out var operation, out port) &&
            (Integral.Integer(port) || port is "char" or "bool" or "bit") && operation is "ColumnSet" or "ColumnAppend";

        private readonly bool hasEdits = plan.Body.Steps.Any(s => Edit(s.Activity.Name, out _));

        internal bool CanRead(string name, int id, string port) =>
            Resolve(name, id) is { } origin && (origin.Port == null || origin.Port == port);

        // A virtual column slot may hold a row or length instead of an
        // offset. Check every use, even dormant ones. Only capture positions
        // (never the iteration source or seed) may pass a version to a step.
        internal bool AdmitEdit(string name, Activity a)
        {
            if (!hasEdits) return false;
            if (a.Type == "bytes" && Resolve(name, a.Id) is { Port: not null }) return true;
            var body = name == "main" ? plan.Body : plan.Functions[name];
            for (int i = 0; i < a.Inputs.Length; i++)
            {
                int id = a.Inputs[i];
                if (body.Steps[id - 1].Activity.Type != "bytes" ||
                    Resolve(name, id) is not { Port: not null } edit) continue;
                if (i >= 2 && Iteration.StepName(a.Name) != null) continue;
                if (ColumnOperation.TryParse(a.Name, out var op, out var port) &&
                    op is "ColumnCount" or "ColumnGet" && port == edit.Port) return true;
                throw new InvalidDataException($"GV3010: {a.Name} cannot consume an updated column at {name} slot {a.Id}.");
            }
            return false;
        }

        private Origin? Resolve(string name, int id)
        {
            if (origins.TryGetValue((name, id), out var known)) return known;
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new InvalidDataException("GV3011: nested column origins exceed the available compiler stack.");
            var result = Find(name, id);
            if (result is { Depth: > MaxEdits })
                throw new InvalidDataException($"GV3011: numeric columns allow at most {MaxEdits} edits and joins per path at {name} slot {id}.");
            return origins[(name, id)] = result;
        }

        // Distinct callers are specialized at their own sites. Merging
        // origins verifies a common schema but emits no extra decision.
        // An unresolved input must never hide an edited input on another edge.
        private static Origin? Merge(Origin? left, Origin? right, bool select)
        {
            if (left?.Port == null && right?.Port == null)
                return left is { } raw && ReferenceEquals(raw.Base, right?.Base) ? raw : null;
            if (left is not { } x || right is not { } y || !ReferenceEquals(x.Base, y.Base) ||
                x.Port != null && y.Port != null && x.Port != y.Port)
                throw new InvalidDataException("GV3010: expected matching column bases and ports on all paths.");
            return new(x.Base, x.Port ?? y.Port, Math.Max(x.Depth, y.Depth) + (select ? 1 : 0));
        }

        private Origin? Find(string name, int id)
        {
            var body = name == "main" ? plan.Body : plan.Functions[name];
            var source = body.Steps[id - 1].Activity;
            if (source is { Name: "Bytes", Bytes: { } bytes })
            {
                if (literals.TryGetValue(bytes, out var canonical)) return new(canonical);
                literals.Add(bytes, bytes);
                return new(bytes);
            }
            if (source.Name is "Copy" or "Require") return Resolve(name, source.Inputs[^1]);
            if (source.Form == Form.Select)
                return Merge(Resolve(name, source.Inputs[1]), Resolve(name, source.Inputs[2]), true);
            if (name == "main" && Edit(source.Name, out var port))
            {
                if (Resolve(name, source.Inputs[0]) is not { } prior || prior.Port != null && prior.Port != port)
                    throw new InvalidDataException($"GV3010: expected an immutable {port} column base at main slot {id}.");
                return new(prior.Base, port, prior.Depth + 1);
            }
            if (name == "main" || source.Form != Form.Argument || source.Id <= 2) return null;

            // ScalarPlan has already verified a finite acyclic step graph
            // and the positional arguments on every incoming iteration.
            callers ??= ColumnCallers(plan);
            Origin? origin = null;
            bool first = true;
            foreach (var (caller, call) in callers[name])
            {
                var next = Resolve(caller, call.Inputs[source.Id - 1]);
                origin = first ? next : Merge(origin, next, false);
                first = false;
            }
            return origin;
        }
    }

    private sealed partial class Schedule
    {
        // Repeated specializations may share a literal but request distinct
        // types. Memoize the scan locally, including invalid (negative) counts.
        private readonly Dictionary<ByteConstant, Dictionary<string, int>> columns =
            new(ReferenceEqualityComparer.Instance);

        private int ColumnLength(ByteConstant bytes, string port)
        {
            if (!columns.TryGetValue(bytes, out var types)) columns.Add(bytes, types = []);
            if (!types.TryGetValue(port, out int count))
            {
                try { count = OwnedColumn.Count(port, bytes.ToArray()); }
                catch (InvalidDataException) { count = -1; }
                types.Add(port, count);
            }
            return count;
        }

        private const int ColumnHeader = 44;
        // An extent is constant or a saved length plus a nonnegative
        // number of appends.
        // Negative constants stand for an invalid window or failed append.
        private readonly record struct Extent(string Port, int Rows, int Slot = -1);
        private readonly Dictionary<int, Extent> editedLengths = [];

        private void Length(Extent size)
        {
            if (size.Slot < 0) Literal(size.Rows);
            else
            {
                Get(size.Slot);
                if (size.Rows != 0) { Literal(size.Rows); Emit(Op.Add); }
            }
        }

        private Extent Size(Activity source, string port) => source.Bytes is { } bytes
            ? new(port, ColumnLength(bytes, port)) : editedLengths[source.Id];

        // Both arms have been scheduled. Reuse the same condition and
        // read only the selected extent. Select slots are free here since
        // row probes use the edit sites and no raw byte address can escape.
        private void JoinColumn(Activity a)
        {
            var left = VersionSource(a.Inputs[1]);
            var right = VersionSource(a.Inputs[2]);
            if (!editedLengths.TryGetValue(left.Id, out var edit) &&
                !editedLengths.TryGetValue(right.Id, out edit)) return;
            var yes = Size(left, edit.Port);
            var no = Size(right, edit.Port);
            // A statically failed append cannot reach this join. If the
            // base is malformed both extents are invalid, including an
            // unedited arm whose validation must wait for its first use.
            if (yes == no || no.Rows < 0) editedLengths[a.Id] = yes;
            else if (yes.Rows < 0) editedLengths[a.Id] = no;
            else
            {
                Count();
                int dst = slots[a.Id];
                Get(slots[a.Inputs[0]]); If();
                Length(yes); Set(dst);
                Else();
                Length(no); Set(dst);
                End();
                editedLengths[a.Id] = new(edit.Port, 0, dst);
            }
        }

        private Activity VersionSource(int id)
        {
            var source = ColumnSource(id, At);
            // An unedited join was proved byte-identical on every path.
            // Take its data only. Demand still runs the original selection.
            while (source.Form == Form.Select && !editedLengths.ContainsKey(source.Id))
                source = ColumnSource(source.Inputs[1], At);
            return source;
        }

        private void LowerColumn(Activity a, string operation, string port, int dst, int index)
        {
            var source = VersionSource(a.Inputs[0]);
            var size = Size(source, port);
            bool append = operation == "ColumnAppend";
            if (append || operation == "ColumnSet")
            {
                // Demand has already evaluated the source, index (for Set)
                // and value in order. Even Count or a later overwrite must
                // observe a failed edit. The byte limit binds before 2^20 rows.
                visitChecks.Add(a.Id);
                int maxRows = ColumnOperation.Capacity(port);
                if (append && size.Slot < 0 && size.Rows >= maxRows) size = new(port, -1);
                editedLengths[a.Id] = append && size.Rows >= 0 ? size with { Rows = size.Rows + 1 } : size;
                if (size.Rows < 0) { Exit(5); return; }
                if (append)
                {
                    if (size.Slot >= 0) { Literal(maxRows); Length(size); Emit(Op.UnsignedLte); FailIf(5); }
                    Length(size);
                }
                else
                {
                    Length(size); Get(index); Emit(Op.UnsignedLte); FailIf(3);
                    Get(index);
                }
                Set(dst);
                return;
            }
            // Invalid opaque bytes are legal literals. The failure belongs
            // here in the selected path, after the index has also succeeded.
            if (size.Rows < 0)
            {
                visitChecks.Add(a.Id);
                Exit(5);
                return;
            }
            if (operation == "ColumnCount")
            {
                Length(size); Set(dst);
                return;
            }

            visitChecks.Add(a.Id);
            if (size.Slot < 0 && size.Rows == 0) { Exit(3); return; }
            Length(size); Get(index); Emit(Op.UnsignedLte); FailIf(3);

            // Resolve a linear prefix as usual. For a choice, the two
            // histories share a single fallback load from the proved base.
            // Never replicate table reads across a branching edit history.
            // Only specialize literal rows after a linear sequence of fixed
            // edits. Keep demand, validation, match and fault sites in place.
            int? row = program == null && !plan.UsesIteration && source.Bytes == null &&
                At(a.Inputs[1]) is { Form: Form.Constant, Name: "Const" } key ? key.Literal : null;
            int branches = 0;
            while (source.Bytes == null && source.Form != Form.Select)
            {
                // Append cannot change an original row. Set must be disjoint.
                if (row != null && source.Inputs is [_, var position, _] &&
                    (At(position) is not { Form: Form.Constant, Name: "Const", Literal: int changed } || changed == row))
                    row = null;
                MatchRow(source, index, dst);
                branches++;
                source = VersionSource(source.Inputs[0]);
            }
            if (source.Form == Form.Select)
            {
                row = null;
                // A 64-bit edit can contain every possible marker. Borrow this
                // read's own ready bit after operand demand and before Remember.
                // Each path writes it and no other activity runs during the probe.
                int hit = port is "long" or "ulong" ? Flag(a.Id) : -1;
                source = ProbeChoice(source, index, dst, hit);
                if (hit >= 0) { Get(hit); Emit(Op.Eqz); }
                else { Get(dst); Literal(UseBase); Emit(Op.Eq); }
                If();
                branches++;
            }
            var literal = source.Bytes!;
            int original = branches == 0 ? size.Rows : ColumnLength(literal, port);
            if (original == 0) Exit(3);
            else
            {
                if (size.Slot >= 0 || original != size.Rows)
                {
                    Literal(original); Get(index); Emit(Op.UnsignedLte); FailIf(3);
                }
                ReadCell(source.Id, literal, port, original, index, dst, row);
            }
            while (branches-- > 0) End();
        }

        private void MatchRow(Activity source, int index, int dst, int hit = -1)
        {
            Count();
            Get(index); Get(slots[source.Id]); Emit(Op.Eq); If();
            Get(slots[source.Inputs[^1]]); Set(dst);
            if (hit >= 0) { Literal(1); Set(hit); }
            Else();
        }

        // Neither a narrower integer nor a Unicode scalar can equal
        // this private i64 marker. A miss defers the one checked base load
        // until the join closes. Both arms have byte-identical base data.
        private const long UseBase = 1L << 32;

        private Activity ProbeChoice(Activity source, int index, int dst, int hit)
        {
            if (source.Bytes != null)
            {
                if (hit >= 0) { Literal(0); Set(hit); }
                else { Literal(UseBase); Set(dst); }
                return source;
            }
            Activity basis;
            if (source.Form == Form.Select)
            {
                Count();
                Get(slots[source.Inputs[0]]); If();
                basis = ProbeChoice(VersionSource(source.Inputs[1]), index, dst, hit);
                Else();
                ProbeChoice(VersionSource(source.Inputs[2]), index, dst, hit);
            }
            else
            {
                MatchRow(source, index, dst, hit);
                basis = ProbeChoice(VersionSource(source.Inputs[0]), index, dst, hit);
            }
            End();
            return basis;
        }

        private static int ColumnWidth(string port) =>
            port switch { "bool" or "bit" => 1, "char" => 4, _ => Integral.Width(port) / 8 };

        private void ReadCell(int id, ByteConstant literal, string port, int count, int index, int dst, int? row)
        {
            // GIVECOL1 has a 44-byte header and tightly packed little-endian
            // cells. Only a bounded, verified index can reach the address math.
            int width = ColumnWidth(port);
            if (literal.Length != ColumnHeader + (long)width * count)
                throw new InvalidDataException("GV3010: unsupported numeric column layout.");
            // ColumnLength validated every cell. Bounds here are independent
            // of emitted guards, including when this path will never execute.
            if (row is int n && n >= 0 && n < count)
            {
                int offset = ColumnHeader + n * width;
                long word = 0;
                for (int i = 0; i < width; i++) word |= (long)literal[offset + i] << (8 * i);
                int shift = Integral.Signed(port) ? 64 - 8 * width : 0;
                Literal(word << shift >> shift); Set(dst);
                return;
            }
            Get(index); Literal(width); Emit(Op.Mul); Literal(ColumnHeader); Emit(Op.Add); Set(dst);
            for (int i = 0; i < width; i++)
            {
                Get(dst);
                if (i != 0) { Literal(i); Emit(Op.Add); }
                Read(id, new(literal));
                if (i != 0) { Literal(8 * i); Emit(Op.Shl); Emit(Op.Or); }
            }
            if (Integral.Signed(port)) Normalize(port);
            Set(dst);
        }
    }
}
