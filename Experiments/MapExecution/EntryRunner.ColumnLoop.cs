// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Debugger = System.Diagnostics.Debugger;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // Derived once from this runner's revalidated plans, never a name or wire hint.
    private readonly Dictionary<Plan, LinearUpdate>? columnLoops;
    private sealed record LinearUpdate(Activity Operation, string Port, bool Replace);

    // One update path may have a mutually exclusive passthrough at a
    // record select. Check every edge, including dormant consumers.
    // The item and stop producers cannot inspect or retain any part of that path.
    private LinearUpdate? FindLinearUpdate(Plan plan)
    {
        if (plan.Roots is not [var root] || root != plan.Result ||
            plan.Steps[root - 1].Activity is not
                { Name: "IterationResult" or "BlockResult", Type: "iteration.bytes", Inputs: [_, var next] })
            return null;

        if (!plan.UsesColumns && plan.Steps[next - 1].Activity.Name != "Field.0") return null;

        Span<int> uses = plan.Steps.Length <= Plan.MaxActivities ? stackalloc int[plan.Steps.Length + 1] : new int[plan.Steps.Length + 1];
        uses.Clear();
        // Accept at most one signed guard, and only for the select below.
        int guard = 0;
        foreach (var step in plan.Steps)
        {
            if (!PureUnordered(step)) return null;
            var a = step.Activity;
            if (!a.Guards.IsEmpty)
            {
                if (a.Guards is not [var predicate] || guard != 0 && guard != predicate) return null;
                guard = predicate;
                uses[Math.Abs(guard)]++;
            }
            foreach (int input in a.Inputs) uses[input]++;
        }

        Activity? Unique(int id, ReadOnlySpan<int> counts)
        {
            while (counts[id] == 1)
            {
                var a = plan.Steps[id - 1].Activity;
                if (a is not { Form: Form.Apply, Name: "Field.0", Inputs: [var owner] }) return a;
                if (counts[owner] != 1 || plan.Steps[owner - 1].Activity is not
                    { Form: Form.Apply, Name: "Record", Inputs: [var field] }) return null;
                id = field;
            }
            return null;
        }

        if (guard != 0 || Unique(next, uses) is not { Form: Form.Apply } update)
            return WrappedUpdate(plan, next, uses, guard);
        if (!plan.UsesColumns || FixedUpdate(update) is not { } match ||
            Unique(update.Inputs[0], uses) is not { Form: Form.Argument, Id: 1, Type: "bytes" })
            return null;
        return match;
    }

    // The first update validates and detaches every cell. Later writes
    // preserve the exact width and scalar constraints of that column.
    private static LinearUpdate? FixedUpdate(Activity update)
    {
        if (update.Form != Form.Apply || !ColumnOperation.TryParse(update.Name, out string operation, out string port) ||
            (!Integral.Integer(port) && port is not ("bool" or "bit" or "char"))) return null;
        return (operation, update.Inputs.Length) switch
        {
            ("ColumnAppend", 2) => new(update, port, false),
            ("ColumnSet", 3) => new(update, port, true),
            _ => null
        };
    }

    private static bool PureUnordered(Step step) =>
        step.Activity is { Effect: Effect.Pure, After.IsEmpty: true } a &&
        step.Previous == null && step.Predecessors.IsDefaultOrEmpty && !EntryRegistry.IsObservation(a.Name);

    // State -> unary records -> update -> optional select -> projections -> next state.
    // No dispatch is replaced. The actual update still has to be demanded.
    private LinearUpdate? WrappedUpdate(Plan plan, int next, ReadOnlySpan<int> uses, int guard)
    {
        int depth = 0;
        while (uses[next] == 1 && plan.Steps[next - 1].Activity is
            { Form: Form.Apply, Name: "Field.0", Inputs: [var owner] })
        {
            next = owner;
            depth++;
        }
        // Only the selected arm is demanded. The bypass must be the same
        // record consumed by the guarded update, with no third consumer.
        int bypass = 0;
        if (guard != 0)
        {
            if (uses[next] != 1 || plan.Steps[next - 1].Activity is not
                { Form: Form.Select, Guards.IsEmpty: true, Inputs: [var test, var yes, var no] } ||
                test != Math.Abs(guard)) return null;
            (next, bypass) = guard > 0 ? (yes, no) : (no, yes);
            if (depth == 1 && plan.Steps[next - 1].Activity.Name == "Record")
                return GuardedArrayUpdate(plan, next, bypass, guard, uses);
        }
        if (depth == 0 || uses[next] != 1 || plan.Steps[next - 1].Activity is not
            { Form: Form.Apply, Inputs.Length: 2 or 3 } call ||
            !call.Name.StartsWith("call.", StringComparison.Ordinal) ||
            !callees.TryGetValue(call.Name[5..], out var helper)) return null;

        int state = call.Inputs[0];
        if (guard != 0 && (call.Guards is not [var scope] ||
            scope != guard || state != bypass)) return null;
        for (int i = 0; i < depth; i++)
        {
            if (uses[state] != (state == bypass ? 2 : 1) || plan.Steps[state - 1].Activity is not
                { Form: Form.Apply, Name: "Record", Inputs: [var child] }) return null;
            state = child;
        }
        if (state != 1 || uses[state] != 1) return null;

        // Match the entire body, including any otherwise dormant consumers.
        // Arguments, one projection per layer, update, then one constructor
        // per layer. Each operation uses the immediately preceding result,
        // except the first projection which reads the record parameter.
        int arity = call.Inputs.Length;
        var steps = helper.Steps;
        if (steps.Length != arity + 2 * depth + 1 || helper.Roots is not [var root] ||
            root != helper.Result || root != steps.Length || !helper.UsesColumns ||
            steps[0].Activity.Form != Form.Argument || steps[0].Activity.Type != call.Type) return null;
        foreach (var step in steps)
            if (!PureUnordered(step) || !step.Activity.Guards.IsEmpty) return null;

        int source = 1;
        for (int i = 0; i < depth; i++)
        {
            var field = steps[arity + i].Activity;
            if (field is not { Form: Form.Apply, Name: "Field.0", Inputs: [var from] } || from != source)
                return null;
            source = field.Id;
        }
        var update = steps[arity + depth].Activity;
        if (FixedUpdate(update) is not { } match || update.Inputs.Length != arity || update.Inputs[0] != source)
            return null;
        // Forward the optional int index and exact element type in parameter order.
        for (int i = 1; i < arity; i++)
        {
            var argument = steps[i].Activity;
            if (argument.Form != Form.Argument || argument.Type != (i == arity - 1 ? match.Port : "int") ||
                update.Inputs[i] != i + 1) return null;
        }
        for (int i = arity + depth + 1; i < steps.Length; i++)
            if (steps[i].Activity is not { Form: Form.Apply, Name: "Record", Inputs: [var input] } || input != i)
                return null;
        return match;
    }

    // Direct array lowering projects the old record, updates and reboxes
    // under the same guard. Only the old record may also feed the select.
    private static LinearUpdate? GuardedArrayUpdate(Plan plan, int next, int bypass, int guard, ReadOnlySpan<int> uses)
    {
        bool Guarded(int id) => plan.Steps[id - 1].Activity.Guards is [var scope] && scope == guard;

        if (uses[next] != 1 || !Guarded(next) || plan.Steps[next - 1].Activity is not
                { Form: Form.Apply, Name: "Record", Inputs: [var result] } ||
            uses[result] != 1 || !Guarded(result) || FixedUpdate(plan.Steps[result - 1].Activity) is not
                { Operation.Inputs: [var data, ..] } update ||
            uses[data] != 1 || !Guarded(data) || plan.Steps[data - 1].Activity is not
                { Form: Form.Apply, Name: "Field.0", Inputs: [var owner] } || owner != bypass ||
            uses[owner] != 2 || plan.Steps[owner - 1].Activity is not
                { Form: Form.Apply, Name: "Record", Guards.IsEmpty: true, Inputs: [1] } || uses[1] != 1)
            return null;
        return update;
    }

    private object StartColumn(Plan step, object seed, IterationSession session) =>
        columnLoops != null && seed is byte[] data && columnLoops.TryGetValue(step, out var match) &&
        !session.IsRecording && !Debugger.IsAttached ? new LinearColumn(match, data) : seed;

    private static object FinishColumn(object state) => state is LinearColumn column ? column.Finish() : state;

    // One execution owns this buffer. Until the first demanded update, it
    // only borrows the seed. In particular a zero-visit loop never decodes it.
    private sealed class LinearColumn(LinearUpdate match, byte[] seed)
    {
        // GIVECOL1 magic, schema digest and little-endian row count.
        private const int CountAt = 8 + 32;
        private const int Header = CountAt + sizeof(int);
        private readonly int width = match.Port switch
        {
            "bool" or "bit" => 1,
            "char" => sizeof(int), // One little-endian Unicode scalar per cell.
            _ => Integral.Width(match.Port) / 8
        };
        private byte[] data = seed;
        private int length;

        internal LinearColumn Update(Activity operation, object? second, object? third, IterationSession session)
            => match.Replace ? Set(operation, (int)second!, third, session) : Append(operation, second, session);

        private Action<long>? Check(Activity operation, bool replace, IterationSession session)
        {
            if (!ReferenceEquals(operation, match.Operation) || replace != match.Replace)
                throw new InvalidOperationException("Unexpected use of a private column.");
            return session.ColumnCharge;
        }

        private LinearColumn Set(Activity operation, int index, object? item, IterationSession session)
        {
            var charge = Check(operation, true, session);
            if (length == 0)
            {
                // The seed can also be a literal, caller alias or independent capture.
                // Set validates the entire input and returns a detached exact-size result.
                data = OwnedColumn.Set(match.Port, data, index, item!, charge);
                length = data.Length;
                return this;
            }

            // A validated seed and a checked item preserve every other cell.
            // A bad index owes the scan debit alone, as in OwnedColumn.Set.
            charge?.Invoke(length);
            if (index < 0 || index >= (length - Header) / width)
                throw new ArgumentOutOfRangeException(nameof(index));
            var value = CheckedWord(item);
            charge?.Invoke(length);
            WriteWord(Header + index * width, value);
            return this;
        }

        private LinearColumn Append(Activity operation, object? item, IterationSession session)
        {
            var charge = Check(operation, false, session);
            if (length == 0)
            {
                // Preserve first-use validation, error order and alias isolation.
                data = OwnedColumn.Append(match.Port, data, item!, charge);
                length = data.Length;
                return this;
            }

            // A checked append preserves canonicality. Only the logical
            // length is charged, including a scan debit on a failed append.
            charge?.Invoke(length);
            var value = CheckedWord(item);
            int end = length + width;
            // The inline byte ceiling already bounds the row count, even at width one.
            if (end > TextConstants.MaxBodyBytes) throw new InvalidDataException("Inline column too large.");
            charge?.Invoke(end);
            if (end > data.Length)
                Array.Resize(ref data, Math.Min(TextConstants.MaxBodyBytes, data.Length * 2));
            WriteWord(length, value);
            length = end;
            return this;
        }

        // Snapshot the checked word before charging for output or writing.
        // Integral.Number rechecks Bit.Value and Rune.Value after host admission.
        private ulong CheckedWord(object? item)
        {
            if (match.Port == "bool")
            {
                if (item is bool flag) return flag ? 1UL : 0UL;
            }
            else if (item?.GetType() == Integral.HostType(match.Port))
                return unchecked((ulong)Integral.Number(item));
            throw new InvalidDataException("Wrong or oversized column element.");
        }

        private void WriteWord(int offset, ulong value)
        {
            Span<byte> word = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(word, value);
            word[..width].CopyTo(data.AsSpan(offset));
        }

        internal byte[] Finish()
        {
            if (length == 0 || match.Replace) return data;
            if (length != data.Length) Array.Resize(ref data, length);
            int count = (length - Header) / width;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(CountAt), count);
            return data;
        }
    }
}
