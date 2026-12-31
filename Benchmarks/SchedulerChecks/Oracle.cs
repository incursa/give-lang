using Monad.Computation;
using Monad.Scheduler;

namespace SchedulerChecks;

// Sequential oracle for pure DAGs. Walk backwards to mark the result closure,
// then evaluate once in slot order. No scheduler, queues, or reliance on timings.
internal sealed class Oracle(Plan plan, long[] args, int[] faults, bool handles = false)
{
    private readonly long[] values = new long[plan.Steps.Length + 1];
    private readonly string[] states = new string[plan.Steps.Length + 1];

    private static long Mix(int id, ReadOnlySpan<long> arguments)
    {
        long x = id;
        foreach (long argument in arguments) x = unchecked(x * 1_000_003 + argument);
        return x;
    }

    private void Evaluate()
    {
        Array.Fill(states, "skipped", 1, plan.Steps.Length);
        states[plan.Result] = "needed";
        for (int i = plan.Steps.Length; i > 0; i--)
        {
            var a = plan.Steps[i - 1].Activity;
            if (states[i] == "needed")
                foreach (int p in a.Inputs.Concat(a.After)) states[p] = "needed";
        }
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (states[a.Id] == "skipped") continue;
            if (a.Inputs.Concat(a.After).Any(p => states[p] != "ok")) states[a.Id] = "blocked";
            else if (a.Form == Form.Apply && faults.Contains(a.Id)) states[a.Id] = "failed";
            else
            {
                states[a.Id] = "ok";
                values[a.Id] = a.Form switch
                {
                    Form.Argument => args[a.Literal!.Value],
                    Form.Constant => a.Literal!.Value,
                    Form.Apply => handles ? a.Id : Mix(a.Id, [.. a.Inputs.Select(p => values[p])]),
                    _ => throw new InvalidOperationException("Unexpected form in pure DAG")
                };
            }
        }
    }

    internal sealed class Fault(int id) : Exception($"fault at slot {id}")
    {
        internal int Id => id;
    }

    internal void Check(string name, CpuPlan cpu, int workers, long grain, Stats stats)
    {
        Evaluate();
        var entered = new int[states.Length];
        var finished = new int[states.Length];
        int active = 0;

        void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException($"{name}, workers={workers}, grain={grain}: {detail}");
        }

        long Invoke(Activity a, ReadOnlySpan<long> inputs, CancellationToken token)
        {
            Require(Interlocked.Increment(ref active) <= workers, "worker budget exceeded");
            try
            {
                Require(Interlocked.Increment(ref entered[a.Id]) == 1, $"slot {a.Id} repeated");
                foreach (int p in a.After.Concat(a.Inputs))
                    if (plan.Steps[p - 1].Activity.Form == Form.Apply)
                        Require(Volatile.Read(ref finished[p]) == 1, $"slot {a.Id} overtook {p}");
                Require(a.Inputs.Length == inputs.Length, $"slot {a.Id} arity");
                for (int i = 0; i < inputs.Length; i++)
                    Require(inputs[i] == values[a.Inputs[i]], $"slot {a.Id} operand {i}");
                if (faults.Contains(a.Id)) throw new Fault(a.Id);
                long value = handles ? a.Id : Mix(a.Id, inputs);
                Volatile.Write(ref finished[a.Id], 1);
                return value;
            }
            finally { Interlocked.Decrement(ref active); }
        }

        var report = cpu.Run(Invoke, args, workers, grain, trace: true);
        Require(active == 0 && !report.Canceled, "did not drain");
        Require(report.Success == (states[plan.Result] == "ok"), "wrong success");
        if (report.Success) Require(report.Value == values[plan.Result], "wrong result");
        Require(report.Errors.Select(f => f.Id).SequenceEqual(Enumerable.Range(1, states.Length - 1)
            .Where(id => states[id] == "failed")) && report.Errors.All(f => f.Error is Fault e && e.Id == f.Id),
            $"unexpected faults {string.Join(", ", report.Errors.Select(f => f.Error.Message))}");
        Require(report.Completed == states.Count(s => s == "ok") && report.Blocked == states.Count(s => s == "blocked")
            && report.Skipped == states.Count(s => s == "skipped") && report.Abandoned == 0
            && report.Started == report.Completed + report.Errors.Length, "slot accounting");
        Require(report.Peak >= 1 && report.Peak <= workers && (workers != 1 || report.Queued == 0), "worker accounting");
        Require(report.Trace.Length == plan.Steps.Length, "trace length");
        var trace = report.Trace.ToDictionary(t => t.Id);
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            int id = a.Id;
            bool started = states[id] is "ok" or "failed";
            Require(entered[id] == (started && a.Form == Form.Apply ? 1 : 0), $"wrong admission {id}");
            var row = trace[id];
            Require(row.State == states[id], $"slot {id} expected {states[id]}, observed {row.State}");
            Require(row.Deps.Order().SequenceEqual(a.Inputs.Union(a.After).Order()), $"slot {id} dependencies");
            if (!started)
            {
                Require(row.Worker == null && row.StartNs == null && row.EndNs == null, $"slot {id} unexpected run");
                continue;
            }
            Require(row.Worker >= 0 && row.Worker < workers && row.ReadyNs <= row.StartNs &&
                row.StartNs <= row.EndNs && row.EndNs <= report.ElapsedNs, $"slot {id} event order");
            foreach (int p in a.Inputs.Concat(a.After))
                Require(trace[p].EndNs <= row.ReadyNs, $"slot {id} ready before {p} settled");
        }
        stats.Add(report);
    }
}

internal sealed class Stats
{
    public int Runs { get; private set; }
    public int Started { get; private set; }
    public int Completed { get; private set; }
    public int Skipped { get; private set; }
    public int Blocked { get; private set; }
    public int Failed { get; private set; }
    public int Peak { get; private set; }
    public int Queued { get; private set; }

    internal void Add(Report report)
    {
        Runs++;
        Started += report.Started;
        Completed += report.Completed;
        Skipped += report.Skipped;
        Blocked += report.Blocked;
        Failed += report.Failed;
        Peak = Math.Max(Peak, report.Peak);
        Queued += report.Queued;
    }
}
