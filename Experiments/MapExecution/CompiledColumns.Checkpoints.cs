// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.MapExecution;

public sealed partial class CompiledColumns
{
    private sealed class EmittedHistory(Body step, LoopCheckpoints plan, Cell[] captures, object seed,
        int start, Session session) : LoopHistory<Cell>(start, seed, session, session.Calls, plan)
    {
        protected override Cell Field(object state, int index) => Product.At(state, index);

        protected override object Wrap(Boundary boundary)
        {
            object Request(Cell[] _, Cell field, Session caller) =>
                boundary.Read(field.Id, out var work) ? work.Value! : work;

            var slots = new Cell[Layout.Activities.Length];
            for (int i = 0; i < slots.Length; i++) slots[i] = new Cell(Request, [], Layout.Activities[i]);
            return new Product(Layout.Project(slots));
        }

        protected override Window Open(int first, int last, object prior, WindowAccount account) =>
            new Pending(step, Proof, (Cell[])captures.Clone(), first, last, prior, account);

        private sealed class Pending(Body step, LoopCheckpoints plan, Cell[] args,
            int first, int end, object prior, WindowAccount account)
            : Window(first, end, prior, account, plan.Root)
        {
            private readonly Session inner = new(account.Token, null, null) { Replay = account, Calls = account.Calls };
            private readonly Stack<Cell> pending = new();
            private Cell[] last = null!;

            protected override void StartVisit(int index, object input)
            {
                args[0] = new(input);
                args[1] = new(index);
                step.Invoke(args, out last, windowed: true);
            }

            protected override object DeferredState()
            {
                var row = new Cell[plan.Fields.Length];
                for (int j = 0; j < row.Length; j++) row[j] = last[plan.Fields[j]];
                return new Product(row);
            }

            protected override IterationResult? Result(Cell cell) =>
                cell.Value is Fault ? null : (IterationResult)cell.Value!;

            protected override bool Resolve(int id, out Cell cell)
            {
                cell = last[id];
                if (pending.Count == 0) pending.Push(cell);
                while (pending.TryPeek(out var work))
                {
                    inner.Check();
                    if (work.Value == null)
                    {
                        if (!work.Windowed) { cell = work; return false; }
                        if (work.Resume(inner) is { } next)
                        {
                            pending.Push(next);
                            continue;
                        }
                    }
                    pending.Pop();
                }
                return true;
            }

            internal override void Close()
            {
                foreach (var work in pending)
                    if (work.Windowed) work.Close();
            }
        }
    }
}
