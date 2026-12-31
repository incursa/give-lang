using Stopwatch = System.Diagnostics.Stopwatch;
using Monad.Computation;

namespace Monad.Scheduler;

public delegate long Kernel(Activity activity, ReadOnlySpan<long> inputs, CancellationToken token);
public sealed record Failure(int Id, Exception Error);
public sealed record SlotTrace(int Id, string Name, int[] Deps, long? ReadyNs, long? StartNs,
    long? EndNs, int? Worker, string State);
public sealed record Report(long Value, bool Canceled, Failure[] Errors, int Started, int Completed,
    int Stopped, int Blocked, int Abandoned, int Skipped, int Peak, int Queued, long ElapsedNs, SlotTrace[] Trace)
{
    public int Failed => Errors.Length;
    public bool Success => !Canceled && Failed == 0;
}

/// <summary>Reusable static schedule for pure scalar DAGs. Types and operation
/// meanings belong to the host. All mutable scheduling state belongs to Run.</summary>
public sealed class CpuPlan
{
    // Synchronous runs nested directly inside a kernel reuse its lane.
    [ThreadStatic] private static bool inKernel;
    private readonly Plan plan;
    private readonly int[][] deps, users;
    private readonly long[] costs, span;
    private readonly int[] order;
    private readonly int arity;
    private readonly bool chain;

    public CpuPlan(Plan plan, Func<Activity, long>? cost = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        this.plan = plan;
        int size = plan.Steps.Length + 1;
        deps = new int[size][];
        costs = new long[size];
        span = new long[size];
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (a.Effect != Effect.Pure || !a.Guards.IsEmpty || a.Form == Form.Select ||
                step.Previous.HasValue || !step.Predecessors.IsDefaultOrEmpty)
                throw new NotSupportedException($"Slot {a.Id}: only pure unguarded CPU plans are supported.");
            if (a.Form == Form.Argument) arity++;
            // Repeated inputs are distinct operands but a single readiness signal.
            deps[a.Id] = [.. a.Inputs.Concat(a.After).Distinct()];
        }
        var needed = new bool[size];
        foreach (int root in plan.Roots) needed[root] = true;
        var edges = new List<int>?[size];
        for (int id = size - 1; id >= 1; --id)
        {
            if (!needed[id]) continue;
            var a = plan.Steps[id - 1].Activity;
            if (a.Form == Form.Apply)
            {
                costs[id] = cost?.Invoke(a) ?? 1;
                if (costs[id] < 0) throw new ArgumentOutOfRangeException(nameof(cost), $"Negative cost at slot {id}.");
            }
            span[id] += Math.Min(costs[id], long.MaxValue - span[id]);
            foreach (int d in deps[id])
            {
                needed[d] = true;
                (edges[d] ??= []).Add(id);
                span[d] = Math.Max(span[d], span[id]);
            }
        }
        order = [.. Enumerable.Range(1, size - 1).Where(id => needed[id])];
        users = edges.Select(list => list?.ToArray() ?? []).ToArray();
        // In a topological order, consecutive demanded slots can only be
        // comparable via a direct edge. A total chain needs no frontier.
        chain = true;
        for (int i = 1; i < order.Length; i++)
            if (!deps[order[i]].Contains(order[i - 1])) { chain = false; break; }
    }

    public Report Run(Kernel apply, long[]? arguments = null, int workers = 2, long grain = 1,
        CancellationToken token = default, bool trace = false)
    {
        ArgumentNullException.ThrowIfNull(apply);
        if ((arguments?.Length ?? 0) != arity) throw new ArgumentException($"Expected {arity} arguments.", nameof(arguments));
        if (workers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workers));
        ArgumentOutOfRangeException.ThrowIfNegative(grain);
        return new Execution(this, apply, arguments ?? [], inKernel || chain ? 1 : workers, grain, token, trace).Run();
    }

    private enum State { Skipped, Waiting, Active, Ok, Failed, Blocked, Stopped }

    private struct Slot
    {
        public State State;
        public int Remaining;
        public bool Poisoned;
        public long Value;
        public Exception? Error;
        public long Ready, Start, End;
        public int Worker;
    }

    private sealed class Execution(CpuPlan graph, Kernel apply, long[] args, int workers,
        long grain, CancellationToken token, bool trace)
    {
        private readonly long origin = Stopwatch.GetTimestamp();
        private readonly Slot[] slots = new Slot[graph.deps.Length];
        private readonly object sync = new();
        private readonly List<Task> dispatches = [];
        private PriorityQueue<int, (int Kind, long Priority, int Id)>? ready;
        private bool[] lanes = [];
        private int running, peak, occupied = 1, heavyReady;

        private long Now() => (long)((Stopwatch.GetTimestamp() - origin) * (1e9 / Stopwatch.Frequency));
        private Activity Node(int id) => graph.plan.Steps[id - 1].Activity;
        private bool Heavy(int id) => Node(id).Form == Form.Apply && graph.costs[id] >= grain;

        public Report Run()
        {
            int heavy = 0;
            foreach (int id in graph.order)
            {
                ref var s = ref slots[id];
                s.State = State.Waiting;
                s.Remaining = graph.deps[id].Length;
                if (workers > 1 && heavy < workers && Heavy(id)) heavy++;
            }

            if (workers == 1 || heavy < 2)
            {
                if (trace)
                    foreach (int id in graph.order)
                        if (slots[id].Remaining == 0) slots[id].Ready = Now();
                // Compiled topological order suffices. No queue, locks or tasks.
                foreach (int id in graph.order)
                {
                    if (token.IsCancellationRequested) break;
                    if (slots[id].State == State.Blocked) continue;
                    Begin(id, 0);
                    Compute(id);
                    Publish(id);
                }
            }
            else
            {
                lanes = new bool[Math.Min(workers, heavy)];
                ready = new(graph.order.Length);
                foreach (int id in graph.order)
                    if (slots[id].Remaining == 0) Offer(id);
                Pump(0);
                // No more work can be published. Also join workers leaving their pumps.
                foreach (var job in dispatches) job.GetAwaiter().GetResult();
            }
            return Finish();
        }

        private void Offer(int id)
        {
            if (trace) slots[id].Ready = Now();
            if (ready == null) return;
            bool heavy = Heavy(id);
            if (heavy) heavyReady++;
            // Expose parallel work by materializing cheap arguments first.
            ready.Enqueue(id, (heavy ? 1 : 0, -graph.span[id], id));
        }

        private void Pump(int lane)
        {
            while (true)
            {
                int id;
                lock (sync)
                {
                    while (ready!.Count == 0 || token.IsCancellationRequested)
                    {
                        if (lane != 0)
                        {
                            lanes[lane] = false;
                            occupied--;
                            return;
                        }
                        if (running == 0) return;
                        Monitor.Wait(sync);
                    }
                    id = ready.Dequeue();
                    bool heavy = Heavy(id);
                    if (heavy) heavyReady--;
                    Begin(id, lane);
                    if (heavy) Fork();
                }
                Compute(id);
                lock (sync)
                {
                    Publish(id);
                    if (lane != 0) Monitor.Pulse(sync);
                }
            }
        }

        // Lane 0 is the caller. Helpers never wait for other helpers or for work.
        // A queued helper has no reserved node, so a delayed pool dispatch cannot
        // strand a ready dependency. The caller can consume the whole frontier.
        private void Fork()
        {
            int target = Math.Min(lanes.Length, running + heavyReady);
            for (int i = 1; occupied < target && i < lanes.Length; ++i)
            {
                if (lanes[i]) continue;
                lanes[i] = true;
                occupied++;
                int lane = i;
                dispatches.Add(Task.Run(() => Pump(lane)));
            }
        }

        private void Begin(int id, int lane)
        {
            ref var s = ref slots[id];
            if (s.State != State.Waiting || s.Remaining != 0 || s.Poisoned)
                throw new InvalidOperationException($"Slot {id} admitted without successful prerequisites.");
            s.State = State.Active;
            s.Worker = lane;
            if (trace) s.Start = Now();
            peak = Math.Max(peak, ++running);
        }

        // This lane owns the slot until publication. Every operand was published
        // under the same monitor used to admit this slot and is now immutable.
        private void Compute(int id)
        {
            ref var s = ref slots[id];
            var a = Node(id);
            try
            {
                if (a.Form == Form.Argument) s.Value = args[a.Literal!.Value];
                else if (a.Form == Form.Constant) s.Value = a.Literal!.Value;
                else
                {
                    Span<long> operands = stackalloc long[a.Inputs.Length];
                    for (int i = 0; i < operands.Length; ++i)
                        operands[i] = slots[a.Inputs[i]].Value;
                    bool previous = inKernel;
                    inKernel = true;
                    try { s.Value = apply(a, operands, token); }
                    finally { inKernel = previous; }
                }
                s.State = State.Ok;
            }
            catch (OperationCanceledException e) when (token.IsCancellationRequested && e.CancellationToken == token)
            {
                s.State = State.Stopped;
            }
            catch (Exception e)
            {
                s.Error = e;
                s.State = State.Failed;
            }
            if (trace) s.End = Now();
        }

        private void Publish(int id)
        {
            running--;
            Release(id);
        }

        private void Release(int id)
        {
            foreach (int next in graph.users[id])
            {
                ref var child = ref slots[next];
                child.Poisoned |= slots[id].State == State.Failed || slots[id].State == State.Blocked;
                if (--child.Remaining != 0) continue;
                if (child.Poisoned)
                {
                    child.State = State.Blocked;
                    Release(next);
                }
                else if (!token.IsCancellationRequested) Offer(next);
            }
        }

        private Report Finish()
        {
            var elapsed = Now();
            bool canceled = token.IsCancellationRequested;
            int ok = 0, stopped = 0, blocked = 0, abandoned = 0;
            var errors = new List<Failure>();
            var events = trace ? new SlotTrace[slots.Length - 1] : [];
            for (int id = 1; id < slots.Length; id++)
            {
                ref var s = ref slots[id];
                switch (s.State)
                {
                    case State.Ok: ok++; break;
                    case State.Failed: errors.Add(new(id, s.Error!)); break;
                    case State.Stopped: stopped++; break;
                    case State.Blocked: blocked++; break;
                    case State.Waiting when canceled: abandoned++; break;
                    case State.Skipped: break;
                    default: throw new InvalidOperationException($"Unresolved slot {id}.");
                }
                if (!trace) continue;
                bool ran = s.State is State.Ok or State.Failed or State.Stopped;
                events[id - 1] = new(id, Node(id).Name, [.. graph.deps[id]],
                    ran || s.Ready != 0 ? s.Ready : null, ran ? s.Start : null, ran ? s.End : null,
                    ran ? s.Worker : null, s.State == State.Waiting ? "abandoned" : s.State.ToString().ToLowerInvariant());
            }
            return new(slots[graph.plan.Result].Value, canceled, [.. errors], ok + errors.Count + stopped,
                ok, stopped, blocked, abandoned, slots.Length - 1 - graph.order.Length, peak, dispatches.Count,
                elapsed, events);
        }
    }
}
