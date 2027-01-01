// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public static partial class ScalarRunner
{
    private sealed partial class BlockExecution
    {
        partial void TryHistory(Invocation caller, Activity call, Plan body, BlockUse reads, LoopValues? values,
            object source, int? end, object seed, ref IEnumerable<Need>? work)
        {
            if (!LoopCheckpoints.Candidate(source, end) || session.GetType() != typeof(IterationSession)) return;
            var plan = LoopCheckpoints.Analyze(call, body, program.Functions, allowText: true);
            if (!plan.Begin(source, end, seed, session, reads, out var bounds)) return;
            var history = new ScalarHistory(program, proof, caller, call, body, values, bounds, session, plan);
            work = RunHistory(history, caller, call, bounds.Last, plan.Root);
        }

        private IEnumerable<Need> RunHistory(ScalarHistory history, Invocation caller, Activity call, int end, int root)
        {
            if (root == 0)
            {
                Save(caller, call, history.End(end));
                yield break;
            }
            var walk = history.Start(end);
            Need next;
            while (!walk.Advance(out next)) yield return next;
            // A failed stop is an ordinary value fault on the step root.
            Save(caller, call, walk.Result ?? Read(next.Owner, next.Id)!);
        }

        private sealed class ScalarHistory(ScalarPlan program, ScalarProof? proof, Invocation caller,
            Activity call, Plan body, LoopValues? values, LoopCheckpoints.Bounds bounds, IterationSession session,
            LoopCheckpoints plan) : LoopHistory<Need>(bounds.First, bounds.Seed, session, null, plan, bounds.Characters)
        {
            protected override Need Field(object state, int index)
            {
                var prior = (State)state;
                return new(prior.Owner, prior.Fields[index]);
            }

            protected override object Wrap(Boundary boundary)
            {
                var owner = new Fields(body, Layout);
                for (int i = 1; i <= Layout.Activities.Length; i++) owner.Values[i] = boundary;
                return new State(owner, Layout.Slots);
            }

            private sealed class Fields(Plan body, FieldLayout layout)
                : Invocation(body, "", -1, null, 0, saved: layout.Activities.Length), ICheckpoint
            {
                public IEnumerator<Need> Request(BlockExecution execution, int slot)
                {
                    var boundary = (Boundary)Values[slot]!;
                    Need result;
                    while (!boundary.Read(layout.Activities[slot - 1], out result)) yield return result;
                    // Read numbers with the producer's type before dropping
                    // its activity id. Preserve faults and skipped slots.
                    byte status = result.Owner.Ready[result.Id];
                    Values[slot] = status == 1 ? execution.Read(result.Owner, result.Id) : result.Owner.Values[result.Id];
                    Ready[slot] = status == 1 ? (byte)2 : status;
                }
            }

            protected override Window Open(int first, int last, object prior, WindowAccount account) =>
                new Pending(new(program, proof, null, new(account.Token, null) { Replay = account }),
                    caller, call, body, values, Proof, first, last, prior, account);

            private sealed class Pending(BlockExecution runner, Invocation caller, Activity call,
                Plan body, LoopValues? values, LoopCheckpoints plan, int first, int end, object prior,
                WindowAccount account) : Window(first, end, prior, account, plan.Root)
            {
                private readonly Stack<Job> pending = new();
                private readonly string name = Iteration.StepName(call.Name)!;
                private Invocation last = null!;

                protected override void StartVisit(int index, object input) =>
                    last = new(body, name, -1, input, Item(index), caller, call, values, windowed: true);

                protected override object DeferredState() => new State(last, plan.Fields);
                protected override IterationResult? Result(Need cell) => cell.Owner.Values[cell.Id] as IterationResult;

                protected override bool Resolve(int id, out Need cell)
                {
                    cell = new(last, id);
                    if (pending.Count == 0) runner.Push(pending, cell);
                    if (runner.Drain(pending) is not { } dependency) return true;
                    cell = dependency;
                    return false;
                }

                internal override void Close() => BlockExecution.Close(pending);
            }
        }
    }
}
