using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Scheduler;

namespace SchedulerChecks;

// Independent geometry for the pinned Task Bench small graphs. No calls to the
// generator, OpenMP listing parser, or producer's native bridge at check time.
internal static class TaskShapes
{
    private static readonly string[] Names = ["trivial", "no_comm", "stencil_1d", "stencil_1d_periodic",
        "dom", "tree", "fft", "all_to_all", "nearest", "spread", "random_nearest"];

    // Bit y means producer y is present. Sampled directly from upstream random_uniform
    // for graph 0, radix 3, little-endian LP64, period 3. See README for the seed.
    private static readonly byte[] RandomMasks = [
        0x01, 0x02, 0x04, 0x08, 0x18, 0x20, 0x40, 0x80,
        0x03, 0x02, 0x04, 0x1c, 0x10, 0x20, 0x40, 0x80,
        0x03, 0x06, 0x06, 0x18, 0x10, 0x20, 0xc0, 0xc0
    ];

    private static IEnumerable<int> Parents(string shape, int t, int x)
    {
        if (t == 0) return [];
        int stride = 1 << ((t - 1) % 3);
        return shape switch
        {
            "trivial" => [],
            "no_comm" => [x],
            "tree" => [x / 2],
            "dom" => [x - 1, x],
            "stencil_1d" or "nearest" => [x - 1, x, x + 1],
            "stencil_1d_periodic" when x == 0 => [0, 1, 7],
            "stencil_1d_periodic" => [x - 1, x, (x + 1) % 8],
            "fft" => [x - stride, x, x + stride],
            "all_to_all" => Enumerable.Range(0, 8),
            "spread" => [x, (x + 2 + t % 3) % 8, (x + 5 + t % 3) % 8],
            "random_nearest" => Enumerable.Range(0, 8).Where(y => (RandomMasks[8 * (t % 3) + x] & (1 << y)) != 0),
            _ => throw new ArgumentException(shape)
        };
    }

    private static (int Edges, int Sinks) Validate(string shape, Plan plan)
    {
        int depth = shape == "no_comm" ? 128 : 16;
        int width = shape == "no_comm" ? 1 : 8;
        int id = 0, edges = 0;
        var sinks = new SortedSet<int>();
        var previous = new Dictionary<int, int>();
        for (int t = 0; t < depth; t++)
        {
            var current = new Dictionary<int, int>();
            for (int x = 0; x < width; x++)
            {
                if (shape == "tree" && x >= (1 << t)) continue;
                if (shape == "dom" && (x > t || t - x > depth - width)) continue;
                var inputs = Parents(shape, t, x).Where(previous.ContainsKey).Select(y => previous[y]).ToArray();
                if (++id >= plan.Steps.Length) throw new InvalidDataException($"{shape} missing point {t}/{x}");
                var a = plan.Steps[id - 1].Activity;
                if (a.Name != $"p{t}_{x}" || a.Form != Form.Apply || a.Type != "int" ||
                    a.Effect != Effect.Pure || !a.Inputs.SequenceEqual(inputs) || !a.Guards.IsEmpty || !a.After.IsEmpty)
                    throw new InvalidDataException($"{shape} wrong point or inputs at {t}/{x}");
                edges += inputs.Length;
                sinks.ExceptWith(inputs);
                sinks.Add(id);
                current.Add(x, id);
            }
            previous = current;
        }
        var end = plan.Steps[^1].Activity;
        if (id + 1 != plan.Steps.Length || plan.Result != id + 1 || plan.Roots is not [_] ||
            end is not { Form: Form.Constant, Literal: 0, Type: "int" } || !end.After.SequenceEqual(sinks))
            throw new InvalidDataException($"{shape} invalid completion gate");
        return (edges, sinks.Count);
    }

    internal static object Check(string directory)
    {
        var rows = new List<object>();
        foreach (string name in Names)
        {
            string key = name + (name == "no_comm" ? "-1-128" : "-8-16");
            byte[] bytes = File.ReadAllBytes(Path.Combine(directory, key + ".json"));
            var export = PlanDocument.Read(bytes).Single();
            if (export.Name != key.Replace('-', '_')) throw new InvalidDataException($"Wrong export for {key}");
            var plan = export.Plan;
            var (edges, sinks) = Validate(name, plan);
            var nodes = plan.Steps.Select(s => s.Activity).ToImmutableArray();
            // Both mutations pass Plan.Create. Only knowledge of the intended
            // shape exposes the dropped sink or missing input.
            void Negative(Activity mutation)
            {
                var changed = Plan.Create(nodes.SetItem(mutation.Id - 1, mutation), plan.Result);
                try { Validate(name, changed); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException($"Undetected mutation for {key}");
            }
            Negative(nodes[^1] with { After = nodes[^1].After.RemoveAt(0) });
            var point = nodes.FirstOrDefault(a => !a.Inputs.IsEmpty);
            Negative(point == null ? nodes[0] with { Name = "p0_1" } : point with { Inputs = point.Inputs.RemoveAt(0) });
            var cpu = new CpuPlan(plan);
            var stats = new Stats();
            foreach (int workers in new[] { 1, 2 })
            foreach (int[] faults in new int[][] { [], [1], [1, nodes.Length - 1] })
                new Oracle(plan, [], faults, handles: true).Check(key, cpu, workers, 1, stats);
            rows.Add(new { key, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                points = plan.Steps.Length - 1, edges, sinks, rejectedMutations = 2, stats });
        }
        return rows;
    }
}
