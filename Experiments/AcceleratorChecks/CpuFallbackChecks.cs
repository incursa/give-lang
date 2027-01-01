// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.MapExecution;

internal static partial class Checks
{
    private static void CpuFallback()
    {
        var plan = new GraphPlan(Bind());
        var cpu = new GraphRunner(plan, clock: new SampleClock());
        var reference = cpu.Run(Sample(), Mode.Cpu, maxIterations: 16);
        Equal(reference, Expected());
        for (int i = 0; i < 12; i++)
        {
            var answer = cpu.Run(Sample(), Mode.Automatic, maxIterations: 16,
                choose: (_, _) => throw new InvalidOperationException("Probed an absent adapter."));
            Equal(answer, reference.Outputs);
            Check(answer.Outage == null && answer.Visits.All(v => v.Route == Route.Cpu &&
                v.Failure == null && v.Recovery == null && v.Transfer == null && v.Planned.Cost == null),
                "An absent adapter reported a device attempt.");
        }
        foreach (var mode in new[] { Mode.Device, Mode.Compare })
            Throws<DeviceUnavailableException>(() => cpu.Run(Sample(), mode));

        // Exercise the real import list without loading a native library.
        // Even the last release function must be checked before submission.
        var names = new HashSet<string>(StringComparer.Ordinal);
        Cl.RequireExports(names.Add);
        foreach (var name in new[] { nameof(Cl.clGetPlatformIDs), nameof(Cl.clBuildProgram),
            nameof(Cl.clEnqueueReadBuffer), nameof(Cl.clFinish), nameof(Cl.clReleaseContext) })
            Check(names.Contains(name), $"Missing loader check for {name}.");
        foreach (var name in names)
        {
            var failure = Throws<DeviceUnavailableException>(() => Cl.RequireExports(n => n != name), name);
            Check(failure is { Failure: DeviceFailure.Unavailable, Stage: DeviceStage.Discovery, NativeStatus: null },
                "An incomplete loader was reported as a device operation.");
        }
        Throws<InvalidOperationException>(() => Cl.RequireExports(_ => throw new InvalidOperationException("resolver")));

        var loader = new TestDevice
        {
            During = () => Cl.RequireExports(name => name != nameof(Cl.clEnqueueReadBuffer))
        };
        var runner = new GraphRunner(plan, loader, new SampleClock());
        for (int i = 0; i < 4; i++)
            Equal(runner.Run(Sample(), Mode.Automatic), reference.Outputs);
        Throws<IterationLimitException>(() => runner.Run(Sample(), Mode.Automatic, maxIterations: 15));
        Check(loader.Attempts == 0, "Probed a device before establishing cost and budget.");
        var recovered = runner.Run(Sample(), Mode.Automatic, maxIterations: 16);
        Equal(recovered, reference.Outputs);
        Order(plan.Graph, recovered);
        Check(recovered.Outage is { Slot: 2, Failure: DeviceFailure.Unavailable, Stage: DeviceStage.Discovery } &&
            recovered.Visits[0].Recovery == "UseReference" && recovered.Visits.Count(v => v.Recovery == "Bypass") == 2 &&
            recovered.Visits.All(v => v.Route == Route.Cpu && v.Transfer == null),
            "Incomplete loader changed the result or attempted a transfer.");
        var next = runner.Run([[2], [4]], Mode.Automatic);
        Equal(next, [2], [0, 1], [1]);
        Check(next.Outage == recovered.Outage && loader.Attempts == 1 && loader.Drains == 1,
            "A change of input size retried an unavailable adapter.");
        foreach (var mode in new[] { Mode.Device, Mode.Compare })
        {
            var required = Throws<DeviceUnavailableException>(() => new GraphRunner(plan, loader).Run(Sample(), mode),
                nameof(Cl.clEnqueueReadBuffer));
            Check(required.Stage == DeviceStage.Discovery, "Required mode concealed the missing import.");
        }
        Check(loader.Attempts == 3 && loader.Drains == 3, "Required mode retried a failed discovery.");
    }
}
