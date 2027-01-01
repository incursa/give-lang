// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // Filter only the final target stream, after local numbering. Keep the
    // original schedule for frozen readers, loops and plans without edits.
    protected void LowerWithEdits(ScalarPlan plan, FrozenProgram? program)
    {
        NumericTarget output = program == null && !plan.UsesIteration && plan.UsesColumns &&
            plan.Body.Steps.Any(s => ColumnOperation.TryParse(s.Activity.Name, out var op, out _) &&
                op is "ColumnSet" or "ColumnAppend")
            ? new EditBranches(this) : this;
        output.Lower(plan, program);
    }

    // Only for acyclic column edits. Leave producer evaluation (including
    // faults) in place. A comparison of two adjacent known pushes can omit
    // both the test and the unselected arm, including a fallback table read.
    private sealed class EditBranches(NumericTarget target) : NumericTarget
    {
        private readonly Stack<(bool? Take, int Stores)> branches = [];
        private readonly List<(int Local, long Value)> pending = [];
        private readonly Dictionary<int, long> known = [];
        private readonly Stack<int> writes = [];
        private int skipped;

        protected override void Start(int inputs, int locals) => target.Start(inputs, locals);

        protected override void Literal(long value)
        {
            if (skipped == 0) pending.Add((-1, value));
        }

        protected override void Get(int local)
        {
            if (skipped != 0) return;
            if (known.TryGetValue(local, out long value)) pending.Add((local, value));
            else { Flush(); target.Get(local); }
        }

        // Replay original pushes verbatim unless their sole consumer folded.
        private void Flush()
        {
            foreach (var (local, value) in pending)
                if (local < 0) target.Literal(value); else target.Get(local);
            pending.Clear();
        }

        protected override void Set(int local)
        {
            if (skipped != 0) return;
            if (pending.Count > 0) known[local] = pending[^1].Value;
            else known.Remove(local);
            if (branches.Count != 0) writes.Push(local);
            Flush();
            target.Set(local);
        }

        protected override void If(Op condition)
        {
            if (skipped != 0) { skipped++; return; }
            bool? take = pending is [var left, var right] ? condition switch
            {
                Op.UnsignedLte => unchecked((ulong)left.Value <= (ulong)right.Value),
                Op.Eq => left.Value == right.Value,
                _ => null
            } : null;
            branches.Push((take, writes.Count));
            if (take == null) { Flush(); target.If(condition); }
            else
            {
                pending.Clear();
                if (!take.Value) skipped = 1;
            }
        }

        // Drop facts for every local written by a conditional arm. Keep
        // earlier constants untouched by either path, even across faults.
        private void Forget(int before)
        {
            while (writes.Count > before) known.Remove(writes.Pop());
        }

        protected override void Else()
        {
            if (skipped > 1) return;
            Flush();
            var (take, before) = branches.Peek();
            if (take == null)
            {
                Forget(before);
                target.Else();
            }
            else skipped = take.Value ? 1 : 0;
        }

        protected override void End()
        {
            if (skipped > 1) { skipped--; return; }
            skipped = 0;
            Flush();
            var (take, before) = branches.Pop();
            if (take == null)
            {
                Forget(before);
                target.End();
            }
        }

        protected override void Emit(Op op)
        {
            if (skipped != 0) return;
            Flush();
            if (op is Op.Loop or Op.Repeat) known.Clear();
            target.Emit(op);
        }

        protected override void ReadTable(NumericTable table)
        {
            if (skipped == 0) { Flush(); target.ReadTable(table); }
        }

        protected override void Exit(int error, int result = -1)
        {
            if (skipped == 0) { Flush(); target.Exit(error, result); }
        }

        protected override void PublishRecord(int[] fields)
        {
            Flush();
            target.PublishRecord(fields);
        }
    }
}
