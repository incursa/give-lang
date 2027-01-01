// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

internal sealed partial class IterationCursor
{
    private ScalarRunner.DelayedField? delayed;

    internal bool ReleaseState<T>(BlockUse use, T visit, Func<T, int, bool> done, Func<T, int, object?> value,
        bool summarize, out object? prior)
    {
        if (use.Release(visit, done, Ordinal, summarize, out prior))
        {
            delayed = null;
            return true;
        }
        if (!summarize || session.Meter != null || session.Loops != null ||
            (Ordinal != 0 && delayed == null) || !use.SinglePending(visit, done, out var update))
        {
            delayed = null;
            return false;
        }
        if (Ordinal == 0) delayed = ScalarRunner.DelayedField.Open(update, session, visit, done);
        if (delayed == null || !delayed.Accepts(update, Ordinal)) return false;

        // This visit needs only the prefix ending immediately before it.
        // Even when the current path differs (e.g. break), that prefix is
        // still valid. Future visits keep their usual chain from here on.
        prior = delayed.Prefix();
        if (!delayed.Append(visit, done, value)) delayed = null;
        return true;
    }
}

public static partial class ScalarRunner
{
    // A guard or an early return can skip a total indefinitely. For one
    // unobserved integer recurrence, save the settled input values needed
    // by the remaining expression. No arithmetic or tests run on append.
    internal sealed class DelayedField
    {
        private readonly BlockUse.Update update;
        private readonly IterationSession session;
        private readonly SavedInput[] inputs;
        private readonly int[] pending, shared;
        private int count;

        private DelayedField(BlockUse.Update update, IterationSession session, SavedInput[] inputs, int[] pending, int[] shared) =>
            (this.update, this.session, this.inputs, this.pending, this.shared) = (update, session, inputs, pending, shared);

        // Keep a stable input once. Varying numbers need one int per row
        // from the first change onward. Never retain a succession of byte
        // arrays, a borrowed view, an exception or a suspended computation.
        private sealed class SavedInput(int slot)
        {
            internal int Slot => slot;
            private object first = null!;
            private int change;
            private List<int>? changes;

            internal bool Capture(int visit, object? value)
            {
                if (value is not (int or bool or byte[])) return false;
                if (visit == 0) { first = value; return true; }
                if (first is byte[]) return ReferenceEquals(value, first);
                if (changes == null)
                {
                    if (first.Equals(value)) return true;
                    change = visit;
                    changes = [];
                }
                changes.Add(value is int number ? number : (bool)value ? 1 : 0);
                return true;
            }

            internal object Read(int visit)
            {
                if (changes == null || visit < change) return first;
                int current = changes[visit - change];
                return first is int ? current : current != 0;
            }
        }

        internal bool Accepts(BlockUse.Update next, long ordinal) => next == update && count == ordinal;
        internal BlockUse.IPrior Prefix() => new Before(this, count);

        private sealed class Before(DelayedField history, int visits) : BlockUse.IPrior
        {
            public int Read(int field) => field == history.update.Field
                ? history.Resolve(visits) : throw new InvalidOperationException("Unexpected delayed field.");
        }

        internal bool Append<T>(T visit, Func<T, int, bool> done, Func<T, int, object?> value)
        {
            if (count == Array.MaxLength) return false;
            foreach (int id in pending)
                if (done(visit, id)) return false;
            foreach (var input in inputs)
                if (!done(visit, input.Slot) || !input.Capture(count, value(visit, input.Slot))) return false;
            count++;
            return true;
        }

        internal static DelayedField? Open<T>(BlockUse.Update update, IterationSession session, T visit,
            Func<T, int, bool> done)
        {
            var body = update.Body;
            int size = body.Steps.Length + 1;
            var saved = new bool[size];
            var owned = new bool[size];
            var phase = new int[size];
            var path = new HashSet<int>();
            var result = Op(body.Result);
            if (body.Roots.Length != 1 || !Allowed(update.Read) || !Op(update.Read).Guards.IsEmpty ||
                !Reduction(update.Output) || !owned[update.Read]) return null;
            // An outstanding producer shared with a different field or
            // completion edge must remain a single live cell in its frame.
            foreach (var step in body.Steps)
            {
                var a = step.Activity;
                if (a.Effect != Effect.Pure || step.Previous != null || !step.Predecessors.IsDefaultOrEmpty ||
                    !a.After.IsEmpty) return null;
                if (owned[a.Id]) continue;
                if (a.Guards.Any(g => owned[Math.Abs(g)])) return null;
                for (int i = 0; i < a.Inputs.Length; i++)
                    if (owned[a.Inputs[i]] && !(a.Id == result.Inputs[1] && i == update.Field)) return null;
            }
            var ids = Enumerable.Range(1, size - 1);
            return new(update, session, [.. ids.Where(id => saved[id]).Select(id => new SavedInput(id))],
                [.. ids.Where(id => owned[id])],
                [.. ids.Where(id => phase[id] == 3)]);

            Activity Op(int id) => body.Steps[id - 1].Activity;

            bool Allowed(int id) => !done(visit, id) && Op(id).Type == "int";

            // A selected leaf either forwards the old value or reads it
            // first in a strict binary operation. Its right operand and all
            // the tests must be independent of the old value.
            bool Reduction(int id)
            {
                if (id == update.Read) return owned[id] = true;
                if (owned[id] || saved[id] || !Allowed(id)) return false;
                var a = Op(id);
                if (!a.Guards.All(path.Contains)) return false;
                owned[id] = true;
                if (a.Form == Form.Select)
                {
                    int test = a.Inputs[0];
                    if (!Expression(test, 1)) return false;
                    for (int arm = 1; arm <= 2; arm++)
                    {
                        int guard = arm == 1 ? test : -test;
                        if (!path.Add(guard) || !Reduction(a.Inputs[arm])) return false;
                        path.Remove(guard);
                    }
                    return true;
                }
                return a.Form == Form.Apply && a.Name is "Add" or "Sub" or "Mul" or "Div" or "Mod" &&
                    a.Inputs is [var left, var right] && left == update.Read &&
                    Reduction(left) && Expression(right, 2) && a.Guards.All(g => Expression(Math.Abs(g), 2));
            }

            bool Expression(int id, int when)
            {
                if (id == update.Read || owned[id] && phase[id] == 0) return false;
                if (done(visit, id)) return saved[id] = true;
                if ((phase[id] & when) != 0) return true;
                var a = Op(id);
                if (a.Type is not ("int" or "bool" or "bytes") && a is not { Name: "Slice", Type: "view" } ||
                    a.Form != Form.Select && a is not { Form: Form.Constant, Type: "int" or "bool" } &&
                    a is not { Form: Form.Apply, Name: "Add" or "Sub" or "Mul" or "Div" or "Mod" or
                        "Copy" or "Flag" or "Truth" or "Not" or "Same" or "Different" or "AtLeast" or
                        "AtMost" or "Greater" or "Less" or "ByteAt" or "ByteCount" or "Slice" }) return false;
                owned[id] = true;
                phase[id] |= when;
                return a.Inputs.All(i => Expression(i, when)) && a.Guards.All(g => Expression(Math.Abs(g), when));
            }
        }

        private int Resolve(int visits)
        {
            if (visits == 0) return update.Initial;
            var body = update.Body;
            var ready = new byte[body.Steps.Length + 1];
            var numbers = new long[ready.Length];
            var values = new object?[ready.Length];
            var apply = new Stack<(int Visit, int Op, int Saved)>();
            var reuse = new Stack<(int Slot, object Value)>();
            // Walk in the same order as recursive demand, using the normal
            // checked primitive evaluator with a fresh memo table per row.
            // A failing later test can suppress the entire earlier sum.
            for (int visit = visits - 1; visit >= 0; visit--)
            {
                var frame = OpenRow(visit);
                int id = update.Output;
                while (body.Steps[id - 1].Activity is { Form: Form.Select } select)
                    id = select.Inputs[(int)frame.Get(select.Inputs[0])! != 0 ? 1 : 2];
                if (id == update.Read) continue;
                apply.Push((visit, id, reuse.Count));
                foreach (int slot in shared)
                    if (ready[slot] is 1 or 2) reuse.Push((slot, frame.Get(slot)!));
            }
            int total = update.Initial;
            while (apply.TryPop(out var item))
            {
                var frame = OpenRow(item.Visit);
                while (reuse.Count > item.Saved)
                {
                    var (id, value) = reuse.Pop();
                    Bind(id, value);
                }
                Bind(update.Read, total);
                total = (int)frame.Get(item.Op)!;
            }
            return total;

            void Bind(int id, object value)
            {
                values[id] = value;
                ready[id] = 2;
            }

            Frame OpenRow(int visit)
            {
                session.Check();
                Array.Clear(ready);
                foreach (var input in inputs) Bind(input.Slot, input.Read(visit));
                return new Frame(null, body, null, 0, null, null, "", visit, ready, numbers,
                    null, null, values, session);
            }
        }
    }
}
