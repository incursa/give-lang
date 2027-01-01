// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

public static partial class ScalarRunner
{
    // Step arguments can refer to the immediately enclosing visit, and a
    // projected local can refer to a much earlier visit. Neither dependency
    // uses the host call stack. Primitive evaluation and fault classification
    // remain shared with ordinary scalar execution.
    private sealed partial class BlockExecution(ScalarPlan program, ScalarProof? proof, Observer? observer, IterationSession session)
    {
        private Dictionary<(Plan, int), BlockUse>? uses;

        private BlockUse Projections(Plan caller, Activity call, Plan body)
        {
            if (!Iteration.Locals(call.Type)) return default;
            uses ??= [];
            if (!uses.TryGetValue((caller, call.Id), out var use))
                uses.Add((caller, call.Id), use = BlockUse.Analyze(caller, call, body));
            return use;
        }

        internal class Invocation(Plan body, string name, int visit, object? first, object item,
            Invocation? caller = null, Activity? call = null, LoopValues? loop = null, bool windowed = false,
            int? saved = null)
        {
            public readonly Plan Plan = body;
            public readonly string Name = name;
            public readonly int Visit = visit;
            public object? First { get; private set; } = first;
            public readonly object Item = item;
            public readonly Invocation? Caller = caller;
            public readonly Activity? Call = call;
            public readonly LoopValues? Loop = loop;
            public readonly bool Windowed = windowed || caller?.Windowed == true;
            public readonly byte[] Ready = new byte[(saved ?? body.Steps.Length) + 1];
            public readonly long[] Numbers = saved == null ? new long[body.Steps.Length + 1] : [];
            public readonly object?[] Values = new object?[(saved ?? body.Steps.Length) + 1];

            // The next state can still refer to this invocation. Once each
            // reachable projection has settled, no such use can reach the
            // previous state. Keep both the cached values and the faults.
            public void ReleaseInput(BlockUse use, IterationCursor cursor, bool summarize)
            {
                if (cursor.ReleaseState(use, this, static (frame, id) => frame.Ready[id] != 0,
                        static (frame, id) => frame.Ready[id] switch
                        {
                            1 when frame.Plan.Steps[id - 1].Activity.Type == "int" => (int)frame.Numbers[id],
                            2 => frame.Values[id],
                            _ => null
                        }, summarize, out object? prior))
                    First = Values[1] = prior;
            }
        }

        internal sealed record State(Invocation Owner, ImmutableArray<int> Fields);
        private readonly record struct Need(Invocation Owner, int Id);
        private readonly record struct Job(Need Need, IEnumerator<Need> Work);

        // The standalone scalar build has no retained-entry window cache.
        // It visits each row directly when the window adapter is absent.
        partial void TryHistory(Invocation caller, Activity call, Plan body, BlockUse reads, LoopValues? values,
            object source, int? end, object seed, ref IEnumerable<Need>? work);

        private interface ICheckpoint
        {
            IEnumerator<Need> Request(BlockExecution execution, int slot);
        }

        internal object Run(object? input)
        {
            var entry = new Invocation(program.Body, "main", -1, input, 0);
            var stack = new Stack<Job>();
            Push(stack, new(entry, entry.Plan.Result));
            try
            {
                Drain(stack);
                return Read(entry, entry.Plan.Result)!;
            }
            finally
            {
                Close(stack);
            }
        }

        private void Push(Stack<Job> stack, Need need)
        {
            if (need.Owner.Ready[need.Id] == 0)
                stack.Push(new(need, need.Owner is ICheckpoint boundary ? boundary.Request(this, need.Id) :
                    Settle(need.Owner, need.Owner.Plan.Steps[need.Id - 1].Activity)));
        }

        private Need? Drain(Stack<Job> stack)
        {
            while (stack.TryPeek(out var job))
            {
                session.Check();
                var (frame, id) = job.Need;
                try
                {
                    if (job.Work.MoveNext())
                    {
                        var next = job.Work.Current;
                        // The outer stack owns captures and earlier boundaries.
                        // They must never spend a reconstructed visit's budget.
                        if (frame.Windowed && !next.Owner.Windowed && next.Owner.Ready[next.Id] == 0)
                            return next;
                        Push(stack, next);
                        continue;
                    }
                }
                catch (Exception error) when (!session.IsObserverFault(error) && Classify(error) != null)
                {
                    if (frame.Ready[id] == 0)
                    {
                        frame.Values[id] = error;
                        frame.Ready[id] = 3;
                        observer?.For(frame).Record(frame.Name, frame.Visit, frame.Plan.Steps[id - 1].Activity,
                            "fault", Classify(error), false);
                    }
                }
                stack.Pop().Work.Dispose();
            }
            return null;
        }

        private static void Close(Stack<Job> stack)
        {
            // Release suspended work from innermost to outermost, including
            // cancellation, quota exhaustion and eviction of a private window.
            while (stack.TryPop(out var pending)) pending.Work.Dispose();
        }

        private object? Evaluate(Invocation f, int id)
        {
            var active = new Frame(program, f.Plan, f.First, f.Item, proof, observer?.For(f),
                f.Name, f.Visit, f.Ready, f.Numbers, null, null, f.Values, session, loop: f.Loop);
            return active.Get(id);
        }

        private object? Read(Invocation frame, int slot)
        {
            if (frame.Ready[slot] == 0) throw new InvalidOperationException("Unsettled block input.");
            return Evaluate(frame, slot);
        }

        private void Save(Invocation frame, Activity a, object value)
        {
            frame.Values[a.Id] = value;
            frame.Ready[a.Id] = 2;
            observer?.For(frame).Record(frame.Name, frame.Visit, a, "value", value, false);
        }

        private IEnumerator<Need> Settle(Invocation frame, Activity a)
        {
            var ids = a.Inputs;
            foreach (int guard in a.Guards)
            {
                int test = Math.Abs(guard);
                yield return new(frame, test);
                if (((int)Read(frame, test)! != 0) != (guard > 0))
                {
                    frame.Ready[a.Id] = 4;
                    observer?.For(frame).Record(frame.Name, frame.Visit, a, "skipped", null, false);
                    yield break;
                }
            }
            foreach (int predecessor in a.After)
            {
                yield return new(frame, predecessor);
                Read(frame, predecessor);
            }
            if (a.Form == Form.Argument && a.Id > 2)
            {
                var parent = frame.Caller!;
                int argument = frame.Call!.Inputs[a.Id - 1];
                yield return new(parent, argument);
                Save(frame, a, Read(parent, argument)!);
                yield break;
            }
            if (a.Name == "BlockState")
            {
                Save(frame, a, new State(frame, ids));
                yield break;
            }
            if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            {
                yield return new(frame, ids[0]);
                object owner = Read(frame, ids[0])!;
                int index = int.Parse(a.Name.AsSpan(11), System.Globalization.CultureInfo.InvariantCulture);
                if (owner is BlockUse.IPrior prior)
                {
                    Save(frame, a, prior.Read(index));
                    yield break;
                }
                var state = (State)owner;
                int field = state.Fields[index];
                yield return new(state.Owner, field);
                Save(frame, a, Read(state.Owner, field)!);
                yield break;
            }
            if (Iteration.StepName(a.Name) is { } target)
            {
                yield return new(frame, ids[0]);
                var source = Read(frame, ids[0])!;
                int? end = null;
                if (Iteration.IsRange(a.Name))
                {
                    yield return new(frame, ids[2]);
                    end = (int)Read(frame, ids[2])!;
                }
                yield return new(frame, ids[1]);
                var state = Read(frame, ids[1])!;
                var body = program.Functions[target];
                var reads = Projections(frame.Plan, a, body);
                // A later projection can still demand an earlier visit. Bind
                // the cells to its producer, never the currently active cursor.
                // Limit storage to one set per top-level loop occurrence.
                var values = frame.Caller == null ? LoopValues.Open(body, a.Id, session) : null;
                if (observer == null && session.Replay == null)
                {
                    IEnumerable<Need>? work = null;
                    TryHistory(frame, a, body, reads, values, source, end, state, ref work);
                    if (work != null)
                    {
                        foreach (var dependency in work) yield return dependency;
                        yield break;
                    }
                }
                using var traversal = new IterationCursor(session, target, source, end);
                while (traversal.MoveNext(out object item))
                {
                    values?.Visit();
                    var visit = new Invocation(body, target, traversal.Index, state, item, frame, a, values);
                    observer?.Bind(visit);
                    yield return new(visit, body.Result);
                    var next = (IterationResult)Read(visit, body.Result)!;
                    session.Check();
                    visit.ReleaseInput(reads, traversal, observer == null && session.Meter == null);
                    state = next.State;
                    if (next.Stop) break;
                }
                Save(frame, a, state);
                yield break;
            }

            // Settle exactly the inputs the common evaluator will demand. A
            // recoverable first input is inspected as a cell, so the evaluator
            // can observe and classify its original failure.
            if (a.Name is "Recover" or "RecoverRecord" or "RecordError" or "ValueOrDefault" or "FailureCode")
            {
                yield return new(frame, ids[0]);
                if (ids.Length == 2 && frame.Ready[ids[0]] == 3) yield return new(frame, ids[1]);
            }
            else if (a.Form == Form.Select || a.Name is "Require" or "OptionalValue" or "PublishOption" or
                     "PublishResult" or "PublishRecordResult")
            {
                yield return new(frame, ids[0]);
                int test = (int)Read(frame, ids[0])!;
                if (a.Form == Form.Select) yield return new(frame, ids[test != 0 ? 1 : 2]);
                else if (a.Name switch
                {
                    "PublishOption" => test == 1,
                    "PublishResult" or "PublishRecordResult" => test == 0,
                    _ => test != 0
                })
                    for (int i = 1; i < ids.Length; i++)
                    {
                        yield return new(frame, ids[i]);
                        Read(frame, ids[i]);
                    }
            }
            else
            {
                foreach (int slot in ids)
                {
                    yield return new(frame, slot);
                    var value = Read(frame, slot);
                    if (slot == ids[0] && ScalarPlan.FoldName(a.Name) != null &&
                        (value is int n ? n : View(value!).Length) is < 0 or > ScalarPlan.MaxIterations)
                        break;
                }
            }
            Evaluate(frame, a.Id);
        }
    }
}
