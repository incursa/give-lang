// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // A yielded group exposes only an unconditional join. The iterator
    // still consumes each outcome in the model's original dependency order.
    private sealed class Siblings(CheckedFrame? source, ImmutableArray<int> ids, bool whole = false) : Cell
    {
        private readonly Cell[]? fields;
        public Siblings(Cell[] fields, bool whole) : this(null, default, whole) => this.fields = fields;
        public bool Whole => whole;
        public int Length => fields?.Length ?? ids.Length;
        public Cell At(int i) => fields == null ? source![ids[i]] : fields[i];
    }

    private sealed class CheckedEvaluation(EntryRunner runner, AsyncSession request, Calls? calls)
        : Evaluation<Cell>(request)
    {
        public async Task<object> Run(object[] inputs)
        {
            var plan = runner.entry.Plan;
            var parameters = Array.ConvertAll(inputs, static input => new Cell { Value = input });
            var slots = runner.Frame(plan, parameters, Session.Token, Session, calls);
            if (Session.Schedule != null) Session.Schedule.Root = slots;
            for (int i = plan.Roots.Length - 1; i >= 0; i--)
                Need(slots[plan.Roots[i]], whole: plan.Roots[i] == plan.Result);
            await Drain().ConfigureAwait(false);
            var result = slots[plan.Result];

            Failure? fault = null;
            foreach (int root in plan.Roots)
            {
                fault ??= slots[root].Fault;
                if (root == plan.Result && result.Value is Product returned)
                    fault ??= returned.Completion.Fault;
            }
            fault?.Throw();
            return runner.Publish(result.Value, Session.Token);
        }

        protected override bool Settled(Cell cell) => !cell.Pending;

        protected override bool Completion(Cell key, out Cell completion)
        {
            completion = (key.Value as Product)?.CompleteFields(true)!;
            return completion != null;
        }

        protected override object? Step(Cell cell)
        {
            var work = cell.Start()!;
            while (work.MoveNext())
            {
                if (work.Current is Siblings group)
                {
                    for (int i = group.Length - 1; i >= 0; i--) Need(group.At(i), group.Whole);
                    return null;
                }
                if (!work.Current.Pending) continue;
                Need(work.Current);
                return null;
            }
            return cell.Value;
        }

        protected override void Finish(Cell cell, object? reply, Exception? error)
        {
            if (error != null)
            {
                cell.Fault = Failure.Capture(error, cell.ValueOrigin, Session);
                cell.Value = null;
            }
            else if (reply != null) cell.Value = reply;
            cell.Finish();
        }

        protected override void Abandon(Cell cell) => cell.Work?.Dispose();
    }

    private sealed class PreparedEvaluation(EntryRunner runner, AsyncSession request, Calls? calls)
        : Evaluation<Demand>(request)
    {
        public async Task<object> Run(object[] inputs)
        {
            var frame = new Invocation(runner.prepared.Value, runner.Proof);
            var plan = frame.Body.Plan;
            if (Session.Schedule != null) Session.Schedule.Root = frame;
            for (int i = 0; i < inputs.Length; i++)
                frame.Slots[i + 1] = new() { Value = inputs[i], Phase = Phase.Done };
            for (int i = plan.Roots.Length - 1; i >= 0; i--)
                Need(frame.At(plan.Roots[i]), whole: plan.Roots[i] == plan.Result);
            await Drain().ConfigureAwait(false);
            var value = frame.Slots[plan.Result].Value;

            Failure? fault = null;
            foreach (int root in plan.Roots)
            {
                fault ??= frame.Slots[root].Fault;
                if (root == plan.Result && value is DeferredRecord returned)
                    fault ??= returned.Completion.Fault;
            }
            fault?.Throw();
            return runner.Publish(value, Session.Token);
        }

        protected override bool Settled(Demand key) => key.State.Phase == Phase.Done;

        protected override bool Completion(Demand key, out Demand completion)
        {
            if (key.State.Value is DeferredRecord product)
            {
                completion = new(product.Owner, 0, product);
                return true;
            }
            completion = default;
            return false;
        }

        protected override object? Step(Demand key)
        {
            if (runner.Advance(key, Session.Token, Session, calls, null) is not { } next)
                return key.State.Value;

            // Advance stopped at one unresolved edge. Only request the
            // remaining edges of this same join. Never look past a guard,
            // selection, projection, fold field, loop visit or call boundary.
            ref var state = ref key.State;
            var frame = key.Owner;
            bool whole = key.Record != null || state.Phase == Phase.After;
            if (key.Record is { } record)
                More(frame, record.Fields, state.Index, record.Fields.Length, true);
            else
            {
                var op = frame.Body.Code[key.Id];
                switch (state.Phase)
                {
                    case Phase.Order: More(frame, op.Order, state.Index, op.Order.Length); break;
                    case Phase.After: More(frame, op.Activity.After, state.Index, op.Activity.After.Length, true); break;
                    case Phase.Inputs: More(frame, op.Activity.Inputs, state.Index, op.Strict); break;
                    case Phase.Iterating:
                        var loop = (IterationWork)state.Value!;
                        var visit = loop.Current!;
                        More(visit, visit.Body.Plan.Roots, loop.NextRoot, visit.Body.Plan.Roots.Length);
                        break;
                }
            }
            Need(next, whole);
            return null;
        }

        private void More(Invocation frame, ImmutableArray<int> edges, int first, int count, bool whole = false)
        {
            for (int i = count - 1; i > first; i--) Need(frame.At(edges[i]), whole);
        }

        protected override void Finish(Demand key, object? reply, Exception? error)
        {
            ref var state = ref key.State;
            if (error != null)
            {
                Abandon(key);
                bool valueOrigin = state.Value is LoopCall || key.FromValue();
                state.Fault = Failure.Capture(error, valueOrigin, Session);
                state.Value = null;
            }
            else if (reply != null) state.Value = reply;
            state.Phase = Phase.Done;
        }

        protected override void Abandon(Demand key)
        {
            if (key.State.Value is IterationWork pending) pending.Cursor.Dispose();
        }
    }
}
