// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.AcceleratorHost;

internal static partial class Checks
{
    private sealed class SampleClock : TimeProvider
    {
        private long time;
        internal long Next = 10000;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Add(ref time, Interlocked.Exchange(ref Next, 10000));
    }

    private static void Automatic(GraphPlan plan)
    {
        var clock = new SampleClock();
        var device = new TestDevice();
        device.During = () => clock.Next = device.Attempts % 3 == 2 ? 20000 : 2000;
        var runner = new GraphRunner(plan, device, clock);
        for (int i = 0; i < 10; i++)
        {
            var answer = runner.Run(Sample(), Mode.Automatic);
            Equal(answer, Expected());
            Check(answer.Visits.Count(v => v.Route == Route.Compare) == (i < 4 ? 0 : 3),
                "Incorrect training sequence.");
        }
        Check(device.Attempts == 18, "Incomplete comparisons.");
        device.During = null;
        Equal(runner.Run([[2], [4]], Mode.Automatic), [2], [0, 1], [1]);
        Check(device.Attempts == 18, "Used a measurement from a different size.");
        var mixed = runner.Run(Sample(), Mode.Automatic);
        Equal(mixed, Expected());
        Order(plan.Graph, mixed);
        Check(mixed.Visits.Select(v => v.Route).SequenceEqual([Route.Device, Route.Cpu, Route.Cpu, Route.Device]),
            "Paired measurements did not lead to mixed execution.");
        using (var doc = JsonDocument.Parse(PlacementReport.Format(plan.ModelId, "auto", 12, "sample", mixed)))
        {
            var visits = doc.RootElement.GetProperty("visits");
            var cost = visits[0].GetProperty("cost");
            Check(cost.GetProperty("cpuMedianUs").GetDecimal() == 1000 &&
                cost.GetProperty("deviceMedianUs").GetDecimal() == 200 &&
                cost.GetProperty("wins").GetInt32() == 5 &&
                cost.GetProperty("uses").GetInt32() == 64 &&
                cost.GetProperty("probesUs").GetDecimal() == 1200 &&
                cost.GetProperty("savingsUs").GetDecimal() == 51200 &&
                cost.GetProperty("reviewIn").GetInt32() == 64, "Lost end-to-end cost evidence.");
            Check(visits[1].GetProperty("reason").GetString() == "too few device wins" &&
                visits[1].GetProperty("cost").GetProperty("wins").GetInt32() == 0 &&
                visits[2].GetProperty("cost").ValueKind == JsonValueKind.Null, "Misattributed a comparison or join.");
        }
        device.FailAt = device.Attempts + 2;
        device.Error = new DeviceUnavailableException(DeviceFailure.Readback, "lost readback");
        var recovered = runner.Run(Sample(), Mode.Automatic);
        Equal(recovered, Expected());
        Check(recovered.Visits[0].Route == Route.Device && recovered.Visits[^1].Failure == DeviceFailure.Readback &&
            device.Drains == 1, "The measured choice could not recover.");
        Check(recovered.Visits[^1].Planned is { Route: Route.Device, ReviewIn: 63, Cost.Wins: 5 } &&
            recovered.Visits[^1].Recovery == "Recompute", "Recovery lost the original cost decision.");
        var offline = runner.Run(Sample(), Mode.Automatic);
        Equal(offline, Expected());
        Check(device.Attempts == device.FailAt && offline.Visits.All(v => v.Planned.Cost == null),
            "History revived an offline device.");
    }

    private static void Placement(GraphPlan plan)
    {
        const int slot = 2, bytes = 8192;
        static void SampleCost(AdaptivePlacement placement, Route route, long cpu, long total = 0,
            int remaining = 64, int length = bytes)
        {
            var choice = placement.Select(slot, length, remaining);
            Check(choice.Route == route, $"Expected {route}, got {choice}.");
            // All mock kernels take one tick. Transfer and launch costs
            // account for the rest. A kernel-only decision will fail.
            Completion? completion = total == 0 ? null : new(0, length, TimeSpan.FromTicks((total - 1) / 2),
                TimeSpan.FromTicks(1), TimeSpan.FromTicks(total / 2));
            placement.Record([new(slot, route, choice.Reason, length, default, default, TimeSpan.FromTicks(cpu),
                TimeSpan.FromTicks(total), completion, null)], remaining);
        }

        AdaptivePlacement Warm(long ticks = 10000)
        {
            var result = new AdaptivePlacement(plan.Graph);
            for (int i = 0; i < 4; i++) SampleCost(result, Route.Cpu, ticks);
            return result;
        }

        static void Trial(AdaptivePlacement policy, long startup, long steady, int remaining = 64, int wins = 5)
        {
            SampleCost(policy, Route.Compare, 10000, startup, remaining + 5);
            for (int i = 0; i < 5; i++)
                SampleCost(policy, Route.Compare, 10000, i < wins ? steady : 10001, remaining + 4 - i);
        }

        Route Price(long startup, long steady, int remaining = 64, int wins = 5)
        {
            var window = Warm();
            Trial(window, startup, steady, remaining, wins);
            return window.Select(slot, bytes, remaining - 1).Route;
        }

        Check(Warm(1562).Select(slot, bytes, 64).Route == Route.Cpu &&
            Warm(1563).Select(slot, bytes, 64).Route == Route.Compare, "CPU cost threshold.");
        var shortRun = Warm();
        Check(shortRun.Select(slot, bytes, 5).Route == Route.Cpu && shortRun.Select(slot, bytes, 6).Route == Route.Compare,
            "Comparison needs a future use.");
        Check(Price(9000, 9000) == Route.Cpu && Price(9000, 8999) == Route.Device, "Strict ten percent margin.");
        Check(Price(5000, 5000, 6) == Route.Cpu && Price(4999, 5000, 6) == Route.Device, "Strict setup payback.");
        Check(Price(1, 10, wins: 3) == Route.Cpu && Price(1, 10, wins: 4) == Route.Device, "Paired win threshold.");
        Check(Price(1, 10000) == Route.Cpu && Price(long.MaxValue, 1) == Route.Cpu, "Ignored transfer or cold cost.");

        var cheap = Warm(1562).Select(slot, bytes, 64);
        Check(cheap is { Reason: "low CPU cost", ReviewIn: 64, Cost: { CpuTicks: 1562, DeviceTicks: null,
            ProbeTicks: null, Wins: null, SavingsTicks: null } }, "Invented costs for an untried device.");
        Check(shortRun.Select(slot, bytes, 5) is { Reason: "short series", Cost: null },
            "A short series reported stale cost evidence.");
        var close = Warm();
        Trial(close, 1, 9000);
        Check(close.Select(slot, bytes, 63) is { Reason: "insufficient device margin", Cost.Wins: 5 },
            "Misreported the exact margin threshold.");
        var breakEven = Warm();
        Trial(breakEven, 5000, 5000, 6);
        Check(breakEven.Select(slot, bytes, 5) is { Reason: "unrecovered probe cost",
            Cost: { ProbeTicks: 30000, SavingsTicks: 30000, Uses: 6 } }, "Misreported exact payback.");
        var extreme = Warm();
        Trial(extreme, long.MaxValue, 1);
        Check(extreme.Select(slot, bytes, 63).Cost?.ProbeTicks == (decimal)long.MaxValue + 5,
            "Clipped the total probe cost.");
        var changing = Warm();
        Trial(changing, 5000, 5000);
        Check(changing.Select(slot + 1, bytes, 64).Route == Route.Cpu &&
            changing.Select(slot, bytes + 1, 64).Route == Route.Cpu, "Reused another region or size.");
        for (int i = 0; i < 64; i++) SampleCost(changing, Route.Device, 0, 5000);
        Trial(changing, 20000, 20000);
        for (int i = 0; i < 64; i++) SampleCost(changing, Route.Cpu, 10000);
        Trial(changing, 20000, 20000);
        Check(changing.Select(slot, bytes, 64).ReviewIn == 128, "Lost the second review interval.");
        for (int i = 0; i < 128; i++) SampleCost(changing, Route.Cpu, 10000);
        Trial(changing, 20000, 20000);
        Check(changing.Select(slot, bytes, 64).ReviewIn == 256, "Lost the third review interval.");
        for (int i = 0; i < 256; i++) SampleCost(changing, Route.Cpu, 10000);
        Trial(changing, 5000, 5000);
        Check(changing.Select(slot, bytes, 64).Route == Route.Device, "Failed to reconsider a persistent loss.");
        for (int i = 1; i <= 4; i++) SampleCost(changing, Route.Cpu, 10000, length: bytes + i);
        Check(changing.Select(slot, bytes, 64).Route == Route.Cpu, "Unbounded size history.");

        var device = new TestDevice();
        var runner = new GraphRunner(plan, device);
        for (int i = 0; i < 12; i++)
            Equal(runner.Run(Sample(), Mode.Automatic, remaining: 0), Expected());
        Check(device.Attempts == 0, "Probed a short series.");
        var traffic = runner.Run(Sample(), Mode.Compare).Visits;
        Check(traffic.Sum(v => v.Uploaded) == 16 && traffic.Sum(v => v.Downloaded) == 16,
            "Staging counts include a CPU join or omit an edge.");
        Throws<ArgumentOutOfRangeException>(() => runner.Run(Sample(), Mode.Automatic, remaining: -1));
    }
}
