// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class Checks
{
    private const string LayeredSource = """
        namespace Layers;

        public record Report {
            bytes mixed;
            bytes tagged;
            bytes shared;
            bytes tag;
            bytes repeat;
        }

        private bytes Invert(bytes xs) {
            var result = Utf8("");
            for (var i = 0; i < ByteCount(xs); i++) {
                result = ConcatBytes(result, Byte(255 - xs[i]));
            }
            return result;
        }

        private int Weighted(bytes xs, int i) {
            if (i < 1) { return 0; }
            if (i >= ByteCount(xs) - 1) { return 0; }
            return (xs[i - 1] + 2 * xs[i] + xs[i + 1] + 2) / 4;
        }

        private bytes Smooth(bytes xs) {
            var result = Utf8("");
            for (var i = 0; i < ByteCount(xs); i++) {
                result = ConcatBytes(result, Byte(Weighted(xs, i)));
            }
            return result;
        }

        private int Magnitude(int delta) {
            if (delta < 0) { return 0 - delta; }
            return delta;
        }

        private int Contrast(bytes xs, int i) {
            if (i < 2) { return 0; }
            if (i >= ByteCount(xs) - 1) { return 0; }
            var strength = 2 * Magnitude(xs[i + 1] - xs[i - 2]);
            if (strength > 255) { return 255; }
            return strength;
        }

        private bytes Edges(bytes xs) {
            var result = Utf8("");
            for (var i = 0; i < ByteCount(xs); i++) {
                result = ConcatBytes(result, Byte(Contrast(xs, i)));
            }
            return result;
        }

        public Report Process(bytes a, bytes b, bytes tag) {
            var shared = Smooth(Invert(a));
            var mixed = Edges(ConcatBytes(shared, Edges(b)));
            return Report(mixed, ConcatBytes(Invert(shared), tag), shared, tag, mixed);
        }
        """;

    private static byte[] Invert(ReadOnlySpan<byte> input)
    {
        var result = new byte[input.Length];
        for (int i = 0; i < input.Length; i++) result[i] = (byte)(255 - input[i]);
        return result;
    }

    private static byte[] Smooth(ReadOnlySpan<byte> input)
    {
        var result = new byte[input.Length];
        for (int i = 1; i + 1 < input.Length; i++)
            result[i] = (byte)((input[i - 1] + 2 * input[i] + input[i + 1] + 2) / 4);
        return result;
    }

    private static byte[] Edges(ReadOnlySpan<byte> input)
    {
        var result = new byte[input.Length];
        for (int i = 2; i + 1 < input.Length; i++)
            result[i] = (byte)Math.Min(255, 2 * Math.Abs(input[i + 1] - input[i - 2]));
        return result;
    }

    private static byte[][] Layers(byte[][] input)
    {
        var shared = Smooth(Invert(input[0]));
        var mixed = Edges([.. shared, .. Edges(input[1])]);
        return [mixed, [.. Invert(shared), .. input[2]], shared, input[2], mixed];
    }

    // The four device candidates have distinct input slots. On a portable
    // run the substitute evaluates each stage directly from its input.
    private sealed class LayerDevice(IByteDevice? hardware, int loss) : IByteDevice
    {
        internal readonly List<int> Submitted = [];
        internal int Drains;

        public Completion Execute(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int slot = branch.Input switch
            {
                0 => 3, 1 => 4, 5 => 6, 3 => 7,
                _ => throw new InvalidOperationException("Unexpected input to a layer.")
            };
            Submitted.Add(slot);
            Completion completion;
            if (hardware != null) completion = hardware.Execute(branch, input, output, token);
            else
            {
                var bytes = slot switch
                {
                    3 => Smooth(Invert(input)),
                    4 or 6 => Edges(input),
                    7 => Invert(input),
                    _ => throw new InvalidOperationException("Unexpected transform.")
                };
                bytes.CopyTo(output);
                completion = new(0, bytes.Length);
            }
            if (slot == loss)
            {
                output.Fill(0xee);
                OpenClDevice.Check(Cl.Resources, DeviceStage.Readback);
            }
            return completion;
        }

        public void Drain()
        {
            Drains++;
            hardware?.Drain();
        }
    }

    private static void LayerRoutes(GraphPlan plan, byte[][] inputs, IByteDevice? hardware)
    {
        int[] eligible = [3, 4, 6, 7];
        int budget = 4 * inputs[0].Length + 2 * inputs[1].Length;
        var original = inputs.Select(x => x.ToArray()).ToArray();
        var expected = Layers(original);
        byte[][] changed = inputs.Select(x => Invert(x)).ToArray();
        var changedResult = Layers(changed);
        Check(!expected[0].SequenceEqual(changedResult[0]), "The alternate input must change the mixed field.");

        void Exercise(int[] selected, int loss, bool compare)
        {
            var device = new LayerDevice(hardware, loss);
            var runner = new GraphRunner(plan, device);
            Decision Pick(int slot, int _) => selected.Contains(slot)
                ? new(compare ? Route.Compare : Route.Device, "selected layer") : new(Route.Cpu, "local layer");
            var run = runner.Run(inputs, Mode.Automatic, maxIterations: budget, choose: Pick);
            Equal(run, expected);
            Order(plan.Graph, run);
            var complete = run.Visits.Where(v => v.Transfer != null).Select(v => v.Slot);
            Check(device.Submitted.Distinct().Count() == device.Submitted.Count &&
                device.Submitted.All(selected.Contains), "A layer was repeated or sent to the wrong processor.");
            // Independent branches can complete in either order.
            Check(complete.Order().SequenceEqual(device.Submitted.Where(s => s != loss).Order()),
                "Lost a completed layer or counted an unconfirmed readback.");
            if (loss < 0)
            {
                Check(run.Outage == null && device.Drains == 0 && device.Submitted.Order().SequenceEqual(selected),
                    "A fault-free assignment did not complete all requested transforms.");
                return;
            }

            Check(device.Drains == 1 && device.Submitted[^1] == loss &&
                run.Outage is { Failure: DeviceFailure.Readback, Stage: DeviceStage.Readback } outage &&
                outage.Slot == loss, "The first damaged result did not disable the queue.");
            var failed = run.Visits.Single(v => v.Failure != null);
            Check(failed.Slot == loss && failed.Route == Route.Cpu &&
                failed.Recovery == (compare ? "UseReference" : "Recompute"),
                "A layer did not recover from the correct source.");
            var pending = run.Visits.Where(v => selected.Contains(v.Slot) && !device.Submitted.Contains(v.Slot));
            Check(pending.All(v => v is { Route: Route.Cpu, Recovery: "Bypass" }),
                "Recovery resubmitted a pending layer.");

            var next = runner.Run(changed, Mode.Automatic, maxIterations: budget,
                choose: (_, _) => throw new InvalidOperationException("Offline placement consulted a stale route."));
            Equal(next, changedResult);
            Check(next.Outage == run.Outage && next.Visits.All(v => v.Route == Route.Cpu && v.Transfer == null),
                "Changed contents revived an offline device.");
        }

        for (int mask = 0; mask < 1 << eligible.Length; mask++)
        {
            int[] selected = eligible.Where((_, bit) => (mask & (1 << bit)) != 0).ToArray();
            Exercise(selected, -1, false);
            foreach (int loss in selected) Exercise(selected, loss, false);
        }
        foreach (int loss in eligible) Exercise(eligible, loss, true);

        var unused = new LayerDevice(hardware, -1);
        var guarded = new GraphRunner(plan, unused);
        Throws<IterationLimitException>(() => guarded.Run(inputs, Mode.Automatic, maxIterations: budget - 1, choose: Device));
        byte[] longTag = new byte[Monad.Runtime.Library.MaxUnits - inputs[0].Length + 1];
        var rejected = guarded.Run([inputs[0], inputs[1], longTag], Mode.Automatic, choose: Device);
        Check(rejected is { Status: 5, Visits.Length: 0, Rejection.Slot: 8 } && rejected.Outputs.All(x => x.Length == 0) &&
            unused.Submitted.Count == 0, "Late join failure published an earlier field or reached a device.");
        Equal(guarded.Run(inputs, Mode.Automatic, maxIterations: budget, choose: Device), expected);
        Check(unused.Submitted.Count == 4, "A preflight rejection disabled the queue.");
        Check(inputs.Zip(original).All(pair => pair.First.SequenceEqual(pair.Second)),
            "Damaged staging changed caller-owned bytes.");
    }

    private static void Layered(bool physical)
    {
        const string entry = "Layers.Process";
        // All three variants are legal source. The stencil proof requires
        // guarded reads and 16-bit intermediates even before a byte clamp.
        foreach (var text in new[]
        {
            LayeredSource.Replace("i < 2", "i < 1"),
            LayeredSource.Replace("xs[i + 1] - xs[i - 2]", "xs[i + 2] - xs[i - 2]"),
            LayeredSource.Replace("2 * Magnitude", "129 * Magnitude")
        })
        {
            var refused = Bind(text, entry);
            Throws<InvalidDataException>(() => new GraphPlan(refused), "GV3010");
        }
        var saved = Bind(LayeredSource, entry).Write();
        var package = EntryPackage.Read(saved);
        var plan = new GraphPlan(package);
        var graph = plan.Graph;
        Check(graph.InputCount == 3 && graph.Nodes is [
                { Sources: [0], Transform.Passes: 2 }, { Sources: [1], Transform.Passes: 1 },
                { Sources: [3, 4], Transform: null }, { Sources: [5], Transform.Passes: 1 },
                { Sources: [3], Transform.Passes: 1 }, { Sources: [7, 2], Transform: null }] &&
            graph.Outputs is [6, 8, 3, 2, 6], "The shared, fused or repeated producer changed.");
        var reference = new EntryRunner(package.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host."));
        byte[][] data = [[0, 251, 2, 13, 255, 128, 51, 172, 43], [255, 41, 62, 0, 172, 39, 7], [8, 0, 255]];
        using var device = physical ? new OpenClDevice() : null;
        var runner = new GraphRunner(plan, device);
        foreach (byte[][] inputs in new byte[][][] { [[], [], []], [[17], [2, 1], []], [[], data[1], data[2]],
            [data[0], [], data[2]], data, [data[0], data[0], data[0]] })
        {
            var expected = Layers(inputs);
            int budget = 4 * inputs[0].Length + 2 * inputs[1].Length;
            var result = (PublishedRecord)reference.RunChecked(inputs, default, new(budget));
            var cpu = runner.Run(inputs, Mode.Cpu, maxIterations: budget);
            Equal(cpu, expected);
            Equal(cpu, (byte[])result.Fields["mixed"], (byte[])result.Fields["tagged"],
                (byte[])result.Fields["shared"], (byte[])result.Fields["tag"], (byte[])result.Fields["repeat"]);
            if (budget > 0)
                Throws<IterationLimitException>(() => reference.RunChecked(inputs, default, new(budget - 1)));
            if (physical) Equal(runner.Run(inputs, Mode.Compare, maxIterations: budget), expected);
        }
        LayerRoutes(plan, data, device);
        Console.WriteLine($"16 assignments and 36 readback losses matched on {device?.Description ?? "the portable device substitute"}.");
        Check(saved.SequenceEqual(package.Write()), "Placement modified the verified package.");
    }
}
