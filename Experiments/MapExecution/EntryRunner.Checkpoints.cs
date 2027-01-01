// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    private static Demand? AdvanceWindows(Demand work)
    {
        ref var state = ref work.State;
        var walk = (LoopHistory<Demand>.Walk)state.Value!;
        if (!walk.Advance(out var dependency)) return dependency;
        state.Value = walk.Result;
        if (walk.Result == null) state.Fault = dependency.State.Fault;
        return null;
    }

    private sealed class PreparedHistory(EntryRunner runner, Invocation caller, Instruction op,
        LoopCheckpoints.Bounds bounds, IterationSession session, Calls? calls)
        : LoopHistory<Demand>(bounds.First, bounds.Seed, session, calls, op.History, bounds.Characters)
    {
        protected override Demand Field(object state, int index)
        {
            var record = (DeferredRecord)state;
            return record.Owner.At(record.Fields[index]);
        }

        protected override object Wrap(Boundary boundary)
        {
            var owner = new Invocation(op.Callee!, null, saved: Layout.Activities.Length);
            for (int i = 0; i < Layout.Activities.Length; i++)
                owner.Slots[i + 1] = new() { Phase = Phase.Checkpoint, Index = Layout.Activities[i], Value = boundary };
            return new DeferredRecord(owner, Layout.Slots);
        }

        protected override Window Open(int first, int last, object prior, WindowAccount account) =>
            new Pending(runner, caller, op, first, last, prior, account);

        private sealed class Pending(EntryRunner runner, Invocation caller, Instruction op,
            int first, int end, object prior, WindowAccount account)
            : Window(first, end, prior, account, op.Callee!.Plan.Result)
        {
            private readonly Stack<Demand> pending = new();
            private readonly IterationSession inner = new(account.Token, null) { Replay = account };
            private readonly Calls? charges = account.Calls;
            private Invocation last = null!;

            protected override void StartVisit(int index, object input)
            {
                last = new Invocation(op.Callee!, null, caller, op.Activity.Inputs, owned: 2, windowed: true);
                last.Slots[1] = new() { Phase = Phase.Done, Value = input };
                last.Slots[2] = new() { Phase = Phase.Done, Value = Item(index) };
            }

            protected override object DeferredState() => new DeferredRecord(last, op.History.Fields);
            protected override IterationResult? Result(Demand cell) =>
                cell.State.Fault == null ? (IterationResult)cell.State.Value! : null;

            protected override bool Resolve(int id, out Demand cell)
            {
                cell = last.At(id);
                if (pending.Count == 0) pending.Push(cell);
                while (pending.TryPeek(out var work))
                {
                    inner.Check();
                    if (!work.Owner.Windowed)
                    {
                        if (!work.Settled) { cell = work; return false; }
                    }
                    else if (runner.Resume(work, inner.Token, inner, charges, null) is { } next)
                    {
                        pending.Push(next);
                        continue;
                    }
                    pending.Pop();
                }
                return true;
            }

            internal override void Close()
            {
                foreach (var work in pending)
                    if (work.Owner.Windowed && work.State.Value is IterationWork loop) loop.Cursor.Dispose();
            }
        }
    }

    private sealed class CheckedHistory(EntryRunner runner, Plan step, LoopCheckpoints proof, Cell[] arguments,
        LoopCheckpoints.Bounds bounds, IterationSession session, Calls? calls)
        : LoopHistory<Cell>(bounds.First, bounds.Seed, session, calls, proof, bounds.Characters)
    {
        protected override Cell Field(object state, int index) => ((Product)state).Fields[index];

        protected override object Wrap(Boundary boundary)
        {
            var slots = new Cell[Layout.Activities.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var field = slots[i] = new Cell();
                field.Work = Await(boundary, Layout.Activities[i], field);
            }
            return new Product(Layout.Project(slots));
        }

        private static IEnumerator<Cell> Await(Boundary boundary, int id, Cell result)
        {
            Cell field;
            while (!boundary.Read(id, out field)) yield return field;
            result.Value = field.Value;
            result.Fault = field.Fault;
        }

        protected override Window Open(int first, int last, object prior, WindowAccount account) =>
            new Pending(runner, step, Proof.Fields, (Cell[])arguments.Clone(), first, last, prior, account);

        private sealed class Pending(EntryRunner runner, Plan step, ImmutableArray<int> fields, Cell[] args,
            int first, int end, object prior, WindowAccount account)
            : Window(first, end, prior, account, step.Result)
        {
            private readonly Stack<Cell> pending = new();
            private readonly IterationSession inner = new(account.Token, null) { Replay = account };
            private readonly Calls? charges = account.Calls;
            private CheckedFrame last = null!;

            protected override void StartVisit(int index, object input)
            {
                args[0] = new() { Value = input };
                args[1] = new() { Value = Item(index) };
                last = runner.Frame(step, args, inner.Token, inner, charges);
            }

            protected override object DeferredState()
            {
                var row = new Cell[fields.Length];
                for (int j = 0; j < row.Length; j++) row[j] = last[fields[j]];
                return new Product(row, true);
            }

            protected override IterationResult? Result(Cell cell) =>
                cell.Fault == null ? (IterationResult)cell.Value! : null;

            protected override bool Resolve(int id, out Cell cell)
            {
                cell = last[id];
                if (pending.Count == 0) pending.Push(cell);
                while (pending.TryPeek(out var work))
                {
                    inner.Check();
                    if (!work.Windowed)
                    {
                        if (work.Pending) { cell = work; return false; }
                    }
                    else if (AdvanceCell(work, inner.Token, inner) is { } next)
                    {
                        if (next.Pending) pending.Push(next);
                        continue;
                    }
                    pending.Pop();
                }
                return true;
            }

            internal override void Close()
            {
                foreach (var work in pending)
                    if (work.Windowed) work.Work?.Dispose();
            }
        }
    }
}
