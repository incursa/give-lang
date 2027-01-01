// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    private static void Overlap(GraphPlan plan)
    {
        // Both independent parents must enter before either one can finish.
        // No elapsed-time threshold is evidence of concurrency.
        foreach (bool lose in new[] { false, true })
        {
            using var parents = new Barrier(2);
            byte[][] values = [.. Sample(), null!, null!, null!, null!];
            Decision[] routes = [new(Route.Device, ""), new(Route.Cpu, ""), new(Route.Cpu, ""), new(Route.Device, "")];
            var calls = new int[4];
            byte[]? Run(int i, bool gpu)
            {
                if (++calls[i] == 1 && i < 2 && !parents.SignalAndWait(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("Independent parents did not overlap.");
                if (lose && gpu) return null;
                if (plan.Graph.Nodes[i].Sources.Any(s => values[s] == null))
                    throw new InvalidOperationException("An input is still pending.");
                return plan.Cpu(i, values);
            }
            GraphRunner.Schedule(plan.Graph, values, routes, Run, default);
            Check(calls.SequenceEqual(lose ? [2, 1, 1, 1] : [1, 1, 1, 1]) &&
                values[5].SequenceEqual(Expected()[1]), "Failed to drain and release the join exactly once.");
        }
    }

    private static EntryPackage MonitorModel()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Monitor.gv"));
        return EntryPackage.Read(Bind(source.Replace("Width = 1024", "Width = 19"), "Monitor.Inspect").Write());
    }

    private static void Reference()
    {
        var model = MonitorModel();
        var plan = new GraphPlan(model);
        Check(plan.Graph.Nodes.Length == 10 && plan.Graph.Outputs is [7, 11, 12], "Unexpected monitor graph.");
        var entry = model.Exports.Single();
        var reference = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host."));
        var random = new Random(713);
        foreach (int[] sizes in new int[][] { [0, 0, 0], [38, 127, 1], [201, 180, 33] })
        {
            byte[][] inputs = sizes.Select(n => new byte[n]).ToArray();
            foreach (var input in inputs) random.NextBytes(input);
            var actual = new GraphRunner(plan).Run(inputs, Mode.Cpu);
            long visits = actual.Visits.Sum(v => (long)v.Bytes * (plan.Graph.Nodes[v.Slot - plan.Graph.InputCount].Transform?.Passes ?? 0));
            var result = (PublishedRecord)reference.RunChecked(inputs, default, new(visits));
            Equal(actual, (byte[])result.Fields["strip"], (byte[])result.Fields["capture"], (byte[])result.Fields["trend"]);
            if (visits > 0)
            {
                Throws<IterationLimitException>(() => reference.RunChecked(inputs, default, new(visits - 1)));
                Throws<IterationLimitException>(() => new GraphRunner(plan).Run(inputs, Mode.Cpu, maxIterations: visits - 1));
            }
            foreach (var branch in plan.Graph.Nodes.Select(n => n.Transform).OfType<Monad.Library.ByteBranch>())
            {
                var metal = branch.EmitMetal();
                Check(metal.NeighborhoodPasses == branch.Passes && metal.ByteOutput &&
                    metal.Source.Contains("kernel void give_step0", StringComparison.Ordinal), "Metal emission changed.");
            }
        }
    }
}
