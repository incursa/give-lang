// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;

internal static partial class Checks
{
    private static void DriverErrors()
    {
        foreach (var (status, stage, expected) in new[]
        {
            (Cl.NotFound, DeviceStage.Discovery, DeviceFailure.Unavailable),
            (Cl.Unavailable, DeviceStage.Readback, DeviceFailure.Unavailable),
            (Cl.NoCompiler, DeviceStage.Build, DeviceFailure.Unavailable),
            (Cl.NoPlatforms, DeviceStage.Discovery, DeviceFailure.Unavailable),
            (Cl.Allocation, DeviceStage.Upload, DeviceFailure.Allocation),
            (Cl.FailedEvent, DeviceStage.Wait, DeviceFailure.Reset),
            (Cl.Resources, DeviceStage.Discovery, DeviceFailure.Unavailable),
            (Cl.Resources, DeviceStage.Build, DeviceFailure.Launch),
            (Cl.Resources, DeviceStage.Allocation, DeviceFailure.Allocation),
            (Cl.Resources, DeviceStage.Upload, DeviceFailure.Upload),
            (Cl.Resources, DeviceStage.Launch, DeviceFailure.Launch),
            (Cl.Resources, DeviceStage.Wait, DeviceFailure.Reset),
            (Cl.Resources, DeviceStage.Readback, DeviceFailure.Readback)
        })
        {
            var error = Throws<DeviceUnavailableException>(() => OpenClDevice.Check(status, stage));
            Check(error.Failure == expected && error.Stage == stage && error.NativeStatus == status,
                "Lost the operation, driver status or outage category.");
        }
        foreach (var stage in Enum.GetValues<DeviceStage>())
        {
            OpenClDevice.Check(0, stage);
            Throws<OutOfMemoryException>(() => OpenClDevice.Check(Cl.HostMemory, stage));
            Throws<InvalidDataException>(() => OpenClDevice.Check(-30, stage));
            Throws<InvalidDataException>(() => OpenClDevice.Check(1, stage));
        }
        Throws<InvalidDataException>(() => OpenClDevice.Check(Cl.Resources, (DeviceStage)99));
    }

    private static void Physical()
    {
        using var device = new OpenClDevice();
        device.Open();
        Console.WriteLine(device.Description);
        PhysicalRecovery(device);
        var plan = new GraphPlan(MonitorModel());
        var runner = new GraphRunner(plan, device);
        var random = new Random(975);
        int runs = 0, passes = 0;
        long uploaded = 0, downloaded = 0;
        foreach (int[] sizes in new int[][] { [0, 0, 0], [1, 2, 3], [38, 127, 1], [201, 180, 33],
            [3193, 1159, 4097], [32769, 65537, 8193], [201, 180, 33] })
        {
            byte[][] input = sizes.Select(n => new byte[n]).ToArray();
            foreach (var bytes in input) random.NextBytes(bytes);
            var reference = runner.Run(input, Mode.Cpu);
            foreach (var mode in new[] { Mode.Compare, Mode.Device, Mode.Automatic })
            {
                var result = runner.Run(input, mode, choose: (slot, _) => slot % 2 == 0
                    ? new(Route.Cpu, "even slot") : new(Route.Device, "odd slot"));
                Equal(result, reference.Outputs);
                Order(plan.Graph, result);
                Check(result.Visits.All(v => v.Failure == null), "Device unavailable during a physical check.");
                if (sizes[0] > 0 && mode == Mode.Automatic)
                    Check(result.Visits.Any(v => v.Route == Route.Device) && result.Visits.Any(v =>
                        v.Route == Route.Cpu && plan.Graph.Nodes[v.Slot - plan.Graph.InputCount].Transform != null),
                        "Both processors must execute transforms.");
                foreach (var v in result.Visits.Where(v => v.Route != Route.Cpu && v.Bytes > 0))
                {
                    Check(v.Uploaded == v.Bytes && v.Downloaded == v.Bytes && v.Transfer?.Status == 0,
                        "Missing physical transfer.");
                    passes += plan.Graph.Nodes[v.Slot - plan.Graph.InputCount].Transform!.Passes;
                    uploaded += v.Uploaded;
                    downloaded += v.Downloaded;
                }
                runs++;
            }
        }
        foreach (string entry in new[] { "Samples.Chain", "Samples.Repeat" })
        {
            var chain = new GraphPlan(Bind(Source, entry, false));
            var test = new GraphRunner(chain, device);
            foreach (int length in new[] { 1, 257, 32767, 524288 })
            {
                var bytes = new byte[length];
                random.NextBytes(bytes);
                var answer = test.Run([bytes], Mode.Compare);
                byte[] scaled = bytes.Select(x => (byte)(x / 4)).ToArray();
                Equal(answer, entry == "Samples.Chain" ? scaled : [.. scaled, .. scaled]);
                Check(answer.Visits.Sum(v => v.Uploaded) == (entry == "Samples.Chain" ? length : 3 * length),
                    "Unexpected round trip between fused passes.");
            }
        }
        Console.WriteLine($"Monitor.Inspect model {plan.ModelId}, {runs} runs, {passes} nonempty GPU passes, " +
            $"{uploaded} bytes uploaded and {downloaded} bytes downloaded.");
    }
}
