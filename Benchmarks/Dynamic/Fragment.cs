using Monad.Computation;

namespace Dynamic;

// Private producer/executor pair. Each argument owns a disjoint chain leading
// to one input of the join. Only the host may expand a completed batch.
internal sealed class Fragment
{
    public const int MaxWidth = (256 - 1) / 6;
    private readonly Plan plan;
    private readonly int width;
    private readonly int stride;

    public Fragment(int width, bool tree)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxWidth);
        this.width = width;
        stride = tree ? 5 : 1;
        List<Activity> steps = [];
        for (int i = 0; i < width; i++)
            steps.Add(new(i + 1, Form.Argument, "Parameter", "job", [], [], [], Literal: i));
        var outputs = new int[width];
        for (int i = 0; i < width; i++)
        {
            int sample = steps.Count + 1;
            steps.Add(new(sample, Form.Apply, "Sample", "sample", [i + 1], [], []));
            if (tree)
            {
                int p = sample + 1;
                steps.Add(new(p, Form.Apply, "CanSplit", "int", [sample], [], []));
                steps.Add(new(p + 1, Form.Apply, "Split", "visit", [sample], [p], []));
                steps.Add(new(p + 2, Form.Apply, "Leaf", "visit", [sample], [-p], []));
                steps.Add(new(p + 3, Form.Select, "Select", "visit", [p, p + 1, p + 2], [], []));
            }
            outputs[i] = steps.Count;
        }
        steps.Add(new(steps.Count + 1, Form.Apply, "Gather", "batch", [.. outputs], [], []));
        plan = Plan.Create([.. steps], steps.Count);
    }

    // No arbitrary plans or host callbacks are accepted. Argument slots are
    // immutable during execution. Every worker writes only its own lane.
    public void Execute(Job[] jobs, Visit[] results, Visit[] slots, Pool pool, Counters counters)
    {
        var join = plan.Steps[plan.Result - 1].Activity;
        for (int i = 0; i < width; i++)
        {
            var arg = plan.Steps[i].Activity;
            slots[arg.Id] = new(jobs[arg.Literal!.Value]);
        }

        pool.Map(width, lane =>
        {
            int first = width + stride * lane;
            for (int index = first; index < first + stride; index++)
            {
                var a = plan.Steps[index].Activity;
                if (a.Guards is [int guard] && slots[Math.Abs(guard)].Split != (guard > 0))
                {
                    slots[a.Id] = default;
                    continue;
                }

                var input = slots[a.Inputs[0]];
                slots[a.Id] = a.Name switch
                {
                    "Sample" => new(input.Job, Kernel.Mix(input.Job.Seed, input.Job.Rounds)),
                    "CanSplit" => input with { Split = input.Job.Remaining > 0 && (input.Hash & 3) != 0 },
                    "Split" => input with { Split = true },
                    "Leaf" => input,
                    "Select" => slots[a.Inputs[input.Split ? 1 : 2]],
                    _ => throw new InvalidDataException(a.Name)
                };
            }
        });

        int skipped = 0;
        for (int i = 0; i < width; i++)
        {
            results[i] = slots[join.Inputs[i]];
            if (stride == 1) continue;

            // A default slot denotes a skipped arm. Each active path is nonzero.
            var select = plan.Steps[join.Inputs[i] - 1].Activity;
            bool skippedSplit = slots[select.Inputs[1]].Job.Path == 0;
            bool skippedLeaf = slots[select.Inputs[2]].Job.Path == 0;
            if (skippedSplit == skippedLeaf || results[i].Job.Path == 0)
                throw new InvalidDataException("Expected exactly one active arm");
            skipped++;
        }
        counters.Executed += plan.Steps.Length - skipped;
        counters.Skipped += skipped;
        counters.MaxSteps = Math.Max(counters.MaxSteps, plan.Steps.Length);
    }
}
