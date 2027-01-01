// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Library;

internal static partial class Checks
{
    // Lose a result after real GPU execution. The hardware stays healthy
    // and the runner receives an unusable staging buffer.
    private sealed class LostReadback(OpenClDevice device, int loseAt) : IByteDevice
    {
        internal int Calls, Drains;
        public Completion Execute(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output,
            CancellationToken token)
        {
            var done = device.Execute(branch, input, output, token);
            if (++Calls == loseAt)
            {
                output.Fill(0xff);
                OpenClDevice.Check(Cl.Resources, DeviceStage.Readback);
            }
            return done;
        }

        public void Drain()
        {
            Drains++;
            device.Drain();
        }
    }

    private static void PhysicalRecovery(OpenClDevice device)
    {
        var plan = new GraphPlan(Bind());
        byte[][] original = Sample();
        var baseline = new GraphRunner(plan).Run(original, Mode.Cpu, maxIterations: 16);
        Equal(baseline, Expected());
        foreach (bool compare in new[] { false, true })
        foreach (int at in new[] { 1, 2 })
        {
            var lost = new LostReadback(device, at);
            var runner = new GraphRunner(plan, lost);
            Decision Choose(int slot, int _) => slot == 3 ? new(Route.Cpu, "small") :
                new(compare ? Route.Compare : Route.Device, "large");
            var run = runner.Run(original, Mode.Automatic, maxIterations: 16, choose: Choose);
            Order(plan.Graph, run);
            Equal(run, baseline.Outputs);
            var recovered = run.Visits.Single(v => v.Failure != null);
            Check(run.Outage is { Stage: DeviceStage.Readback, NativeStatus: Cl.Resources } &&
                recovered.Slot == (at == 1 ? 2 : 5) && recovered.Recovery == (compare ? "UseReference" : "Recompute"),
                "Lost readback did not identify the missing slot.");
            Check(run.Visits.Count(v => v.Transfer != null) == at - 1 && recovered.Transfer == null,
                "A corrupted buffer counted as completed or discarded a verified slot.");
            Equal(runner.Run(original, Mode.Automatic, choose: Choose), baseline.Outputs);
            Check(lost.Drains == 1 && lost.Calls == at, "Lost physical readback was retried.");
        }
        Console.WriteLine("Four injected readback losses after real GPU execution matched the CPU.");
    }
}
