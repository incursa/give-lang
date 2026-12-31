using Monad.Computation;

namespace Monad.Optimization;

/// <summary>Nanoseconds per occurrence. Slot estimates override operation estimates.
/// DefaultNs is a structural estimate only. DefaultApplyNs explicitly prices all pure applies.</summary>
public sealed record CostProfile
{
    public int Workers { get; init; } = 2;
    public long ForkNs { get; init; } = 2500;
    public long DefaultNs { get; init; } = 1;
    public long? DefaultApplyNs { get; init; }
    public Dictionary<string, long> CostNs { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<int, long> SlotNs { get; init; } = [];

    internal void Validate(int count)
    {
        // Even a critical path containing every slot must fit Int64.
        static bool Invalid(long value) => value < 0 || value > long.MaxValue / 256;
        if (Workers is < 1 or > 256 || Invalid(ForkNs) || Invalid(DefaultNs) ||
            (DefaultApplyNs is long apply && Invalid(apply)) ||
            CostNs == null || SlotNs == null ||
            CostNs.Any(p => string.IsNullOrWhiteSpace(p.Key) || Invalid(p.Value)) ||
            SlotNs.Any(p => p.Key < 1 || p.Key > count || Invalid(p.Value)))
            throw new InvalidDataException("Invalid workers, duration, operation name or slot in cost profile.");
    }

    internal (long Cost, bool Priced) Estimate(Activity a)
    {
        if (SlotNs.TryGetValue(a.Id, out var cost) || CostNs.TryGetValue(a.Name, out cost))
            return (cost, true);
        if (a.Form == Form.Apply && a.Effect == Effect.Pure && DefaultApplyNs is long estimate)
            return (estimate, true);
        return (a.Form == Form.Apply ? DefaultNs : 0, false);
    }
}

public sealed record Decision(int Id, string Action, string Reason, long CostNs,
    long? StartNs, long? FinishNs, int? Peer, int? FuseInto);
public sealed record Alternative(int[] Predicates, long WorkNs, long SpanNs,
    int[] CriticalPath, Decision[] Decisions);
public sealed record OptimizationReport(bool Complete, Alternative[] Alternatives);

/// <summary>Analyze successful demand traces without calling providers or changing the input plan.</summary>
public static class Optimizer
{
    public const int AlternativeLimit = 16;

    public static OptimizationReport Analyze(Plan plan, CostProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        profile ??= new();
        profile.Validate(plan.Steps.Length);
        var pending = new Stack<Dictionary<int, bool>>();
        pending.Push([]);
        var reports = new List<Alternative>();
        while (reports.Count < AlternativeLimit && pending.TryPop(out var assumptions))
        {
            var trace = new Trace(plan, profile, assumptions, pending);
            reports.Add(trace.Run());
        }
        return new(pending.Count == 0, [.. reports]);
    }

    // Each demanded occurrence waits in stages. Delay demand for the next stage
    // until the last completion of the current one, even for an unguarded input
    // behind a Select or an After gate. Shared slots start on their first demand.
    private sealed class Slot(Step step)
    {
        internal Activity A => step.Activity;
        internal Step Step => step;
        internal Queue<int[]> Stages { get; } = new();
        internal List<int> Waiters { get; } = [];
        internal bool Demanded, Skipped, Done, Priced;
        internal int Remaining, Cause;
        internal long Cost, Start, Finish;
    }

    private sealed class Trace(Plan plan, CostProfile profile, Dictionary<int, bool> assumptions,
        Stack<Dictionary<int, bool>> pending)
    {
        private readonly Slot[] slots = [.. plan.Steps.Select(step => new Slot(step))];
        private readonly PriorityQueue<int, (long Time, int Id)> events = new();
        private Slot Get(int id) => slots[id - 1];

        private bool Test(int id)
        {
            if (Get(id).A is { Form: Form.Constant, Literal: int literal }) return literal != 0;
            if (assumptions.TryGetValue(id, out bool value)) return value;
            pending.Push(new(assumptions) { [id] = true });
            return assumptions[id] = false;
        }

        private void Demand(Slot s, long now, int cause)
        {
            if (s.Demanded) return;
            s.Demanded = true;
            var a = s.A;
            if (s.Step.Previous is int previous) s.Stages.Enqueue([previous]);
            if (!s.Step.Predecessors.IsDefaultOrEmpty) s.Stages.Enqueue([.. s.Step.Predecessors]);
            foreach (int guard in a.Guards)
            {
                s.Stages.Enqueue([Math.Abs(guard)]);
                if (Test(Math.Abs(guard)) != (guard > 0))
                {
                    s.Skipped = true;
                    break;
                }
            }
            if (!s.Skipped)
            {
                (s.Cost, s.Priced) = profile.Estimate(a);
                if (!a.After.IsEmpty) s.Stages.Enqueue([.. a.After]);
                if (a.Form == Form.Select)
                {
                    s.Stages.Enqueue([a.Inputs[0]]);
                    s.Stages.Enqueue([a.Inputs[Test(a.Inputs[0]) ? 1 : 2]]);
                }
                else if (!a.Inputs.IsEmpty) s.Stages.Enqueue([.. a.Inputs]);
            }
            Advance(s, now, cause);
        }

        private void Advance(Slot s, long now, int cause)
        {
            while (s.Stages.TryDequeue(out var stage))
            {
                foreach (int id in stage)
                {
                    var input = Get(id);
                    if (input.Done) continue;
                    s.Remaining++;
                    input.Waiters.Add(s.A.Id);
                    Demand(input, now, cause);
                }
                if (s.Remaining != 0) return;
            }
            s.Cause = cause;
            s.Start = now;
            s.Finish = now + s.Cost;
            events.Enqueue(s.A.Id, (s.Finish, s.A.Id));
        }

        internal Alternative Run()
        {
            foreach (int root in plan.Roots) Demand(Get(root), 0, 0);
            int last = 0;
            while (events.TryDequeue(out int id, out _))
            {
                var s = Get(id);
                s.Done = true;
                last = id;
                foreach (int waiter in s.Waiters)
                {
                    var consumer = Get(waiter);
                    if (--consumer.Remaining == 0) Advance(consumer, s.Finish, id);
                }
            }
            var path = new List<int>();
            for (int id = last; id != 0; id = Get(id).Cause) path.Add(id);
            path.Reverse();
            return new([.. assumptions.OrderBy(p => p.Key).Select(p => p.Value ? p.Key : -p.Key)],
                slots.Sum(s => s.Cost), Get(last).Finish, [.. path], Decide());
        }

        // Conservative syntactic coarsening. Count even otherwise dormant uses.
        // A guarded, shared, observable or explicitly gated value stays materialized.
        private int?[] Fusion()
        {
            var uses = new int[slots.Length + 1];
            var targets = new int?[uses.Length];
            foreach (int id in plan.Roots) uses[id]++;
            foreach (var s in slots)
            {
                foreach (int id in s.A.Inputs) uses[id]++;
                foreach (int id in s.A.After) uses[id]++;
                foreach (int guard in s.A.Guards) uses[Math.Abs(guard)]++;
            }
            static bool Simple(Slot s) => s.Demanded && s.A is
                { Form: Form.Apply, Effect: Effect.Pure, Guards.IsEmpty: true, After.IsEmpty: true };
            foreach (var consumer in slots)
            {
                if (!Simple(consumer) || consumer.A.Inputs.Length != 1) continue;
                int id = consumer.A.Inputs[0];
                if (uses[id] == 1 && Simple(Get(id)) && Get(id).Priced && Get(id).Cost <= profile.ForkNs)
                    targets[id] = consumer.A.Id;
            }
            return targets;
        }

        private Decision[] Decide()
        {
            var fuse = Fusion();
            var result = new Decision[slots.Length];
            foreach (var wave in slots.GroupBy(s => s.Start))
            {
                var ready = new List<Slot>();
                foreach (var s in wave)
                {
                    if (!s.Demanded) Set(s, "unused", "not-demanded");
                    else if (s.Skipped) Set(s, "skip", "guard-false");
                    else if (s.A.Effect != Effect.Pure) Set(s, "host", "host-effect");
                    else if (s.A.Form != Form.Apply) Set(s, "inline", "structural");
                    else if (!s.Priced) Set(s, "inline", "unprofiled");
                    else if (profile.Workers == 1) Set(s, "inline", "single-worker");
                    else if (s.Cost <= profile.ForkNs) Set(s, "inline", "below-cutoff");
                    else ready.Add(s);
                }
                if (ready.Count == 0) continue;
                var peers = ready.OrderByDescending(s => s.Cost).ThenBy(s => s.A.Id).ToArray();
                Set(peers[0], "inline", peers.Length == 1 ? "no-peer" : "local-anchor",
                    peers.Length == 1 ? null : peers[1].A.Id);
                for (int i = 1; i < peers.Length; i++)
                {
                    if (i < profile.Workers) Set(peers[i], "fork", "profitable-pair", peers[0].A.Id);
                    else Set(peers[i], "inline", "worker-limit");
                }
            }
            return result;

            void Set(Slot s, string action, string reason, int? peer = null) =>
                result[s.A.Id - 1] = new(s.A.Id, action, reason, s.Cost,
                    s.Demanded ? s.Start : null, s.Demanded ? s.Finish : null, peer, fuse[s.A.Id]);
        }
    }
}
