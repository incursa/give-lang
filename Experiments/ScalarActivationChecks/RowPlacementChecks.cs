// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Stream = Monad.MapExecution.GiveComponent<RowPlacementChecks.Line[], RowPlacementChecks.Day[]>.BatchRunner;

internal static class RowPlacementChecks
{
    [GiveRecord("Sales.Line")] internal readonly record struct Line(int Store, int Receipt, int Quantity, int Cents);
    [GiveRecord("Sales.Daily")] internal readonly record struct Day(int Lines, int Units, int Amount, int Largest);

    // A synthetic clock exercises changes of policy. No decision in this
    // suite depends on how fast the actual hardware happens to be.
    private sealed class Clock : TimeProvider
    {
        internal long Cpu = 1000;
        internal long? Device;
        private long tick;
        public override long TimestampFrequency => 1000000;
        public override long GetTimestamp()
        {
            tick += Device ?? Cpu;
            Device = null;
            return tick;
        }
    }

    private static Day[] Sum(IEnumerable<Line> rows)
    {
        var totals = new Day[16];
        foreach (var line in rows)
        {
            var day = totals[line.Store];
            int cost = line.Quantity * line.Cents;
            totals[line.Store] = new(day.Lines + 1, day.Units + line.Quantity, day.Amount + cost,
                Math.Max(day.Largest, cost));
        }
        return totals;
    }

    internal static void Run()
    {
        int checks = 0, calls = 0;
        void Check(bool ok, string what)
        {
            if (!ok) throw new Exception(what);
            checks++;
        }
        void Refuse<T>(Action attempt) where T : Exception
        {
            try { attempt(); }
            catch (T) { checks++; return; }
            throw new Exception($"Missing {typeof(T).Name}");
        }

        string path = Path.Combine(AppContext.BaseDirectory, "orders", "Sales.gv");
        var component = GivePackage.BindComponent<Line[], Day[]>("Sales.Close", [new(File.ReadAllText(path), path)]);
        var clock = new Clock();
        var rows = Enumerable.Range(0, 512).Select(i => new Line(i % 16, int.MinValue, i % 4 + 1, i % 10 + 1)).ToArray();
        long cost = 100;
        Action<int[]>? after = null;
        int[] Device(GroupedRows proof, int[] data, int count, CancellationToken token)
        {
            calls++;
            clock.Device = cost;
            Check(proof.Reads.SequenceEqual([0, 2, 3]) && data.Length == count * 3, "Wrong read set");
            var expected = Sum(Enumerable.Range(0, count)
                .Select(i => new Line(data[i], 0, data[count + i], data[2 * count + i])));
            var cells = expected.SelectMany(day => new[] { day.Lines, day.Units, day.Amount, day.Largest }).ToArray();
            Array.Fill(data, -1);
            after?.Invoke(cells);
            return cells;
        }
        Stream New() => new(component, Device, 2, clock);
        var stream = New();
        void Verify(Line[] input, string execution, string? shape)
        {
            var result = stream.Run(input, out var report);
            Check(report.Path == execution && report.Placement == shape,
                $"Expected {execution}/{shape}, got {report.Path}/{report.Placement}");
            Check(result.SequenceEqual(Sum(input)), "Wrong table including empty groups");
        }
        void Train(Line[] input, string shape)
        {
            for (int i = 0; i < 8; i++) Verify(input, "grouped", shape);
            for (int i = 0; i < 6; i++) Verify(input, "compare", shape);
        }
        Check(component.RequiresRowBounds, "Need a fresh range proof per invocation");
        Refuse<ArgumentOutOfRangeException>(() => component.CreateBatchRunner(Device, 0));
        Refuse<ArgumentNullException>(() => component.CreateBatchRunner(null!));
        Verify([], "grouped", "Small");
        for (int i = 0; i < 24; i++) Verify(rows[..255], "grouped", "Small");
        Check(calls == 0, "Opened a device for a small batch");
        Train(rows, "Spread");
        Verify(rows, "device", "Spread");
        // A different bound, same row extent, same distribution.
        var changed = rows.ToArray();
        changed[3] = changed[3] with { Quantity = 6 };
        Verify(changed, "device", "Spread");
        var single = rows.Select(x => x with { Store = 1 }).ToArray();
        var clustered = rows.Select((x, i) => x with { Store = i / 32 }).ToArray();
        var skew = rows.Select((x, i) => x with { Store = i % 3 }).ToArray();
        Train(single, "Single");
        Verify(single, "device", "Single");
        Train(clustered, "Clustered");
        Verify(clustered, "device", "Clustered");
        Train(skew, "Few");
        Verify(skew, "device", "Few");
        Verify(skew[..256], "grouped", "Few");
        Train(rows, "Spread");

        // A bounded credit is eligible even outside the distribution sample.
        int before = calls;
        var credit = rows.ToArray();
        credit[3] = credit[3] with { Quantity = -1 };
        Verify(credit, "device", "Spread");
        Check(calls == before + 1 && component.RunChecked(credit).SequenceEqual(Sum(credit)), "Signed credit changed");

        // One such credit fits, but a store's 32 rows at this lower bound would overflow.
        before = calls;
        credit[3] = credit[3] with { Quantity = -100_000_000, Cents = 1 };
        Verify(credit, "prepared", null);
        Check(calls == before && component.RunChecked(credit).SequenceEqual(Sum(credit)), "Unproved credit went to the device");
        Verify(rows, "grouped", "Spread");
        var ordinary = stream.Run(rows, out var limited, iterations: new(10000));
        Check(limited.Path == "prepared" && calls == before && ordinary.SequenceEqual(Sum(rows)), "Ignored a visit policy");
        Refuse<IterationLimitException>(() => stream.Run(rows, out _, iterations: new(5)));
        Refuse<EntryCallLimitException>(() => stream.Run(rows, out _, callLimit: 1));
        Check(before == calls, "Budgeted work dispatched");

        // A cancellation can enter the host during a dispatch. Device
        // completion must still precede the canceled result.
        stream = New();
        Train(rows, "Spread");
        using var cancel = new CancellationTokenSource();
        bool drained = false;
        after = _ => { cancel.Cancel(); drained = true; };
        try
        {
            stream.Run(rows, out _, cancel.Token);
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException e) { Check(drained && e.CancellationToken == cancel.Token, "Token or drain lost"); }
        after = null;
        Verify(rows, "grouped", "Spread");
        before = calls;
        Refuse<OperationCanceledException>(() => stream.Run(rows, out _, cancel.Token));
        Check(calls == before, "Canceled call touched the device");

        foreach (bool duringProbe in new[] { true, false })
        {
            stream = New();
            if (duringProbe) for (int i = 0; i < 8; i++) Verify(rows, "grouped", "Spread");
            else Train(rows, "Spread");
            before = calls;
            after = _ => throw new GroupedDeviceUnavailableException("drained");
            Verify(rows, "cpu-fallback", "Offline");
            after = null;
            for (int i = 0; i < 16; i++) Verify(rows, "grouped", "Offline");
            Check(calls == before + 1, "Retried an unavailable device");
        }

        // The comparison must check all cells. The first change is
        // within the numeric bounds and changes no column sum.
        foreach (var injection in new Action<int[]>[]
        {
            cells => (cells[2], cells[6]) = (cells[6], cells[2]),
            cells => cells[0] = -1,
            cells => throw new InvalidDataException("corrupt status")
        })
        {
            stream = New();
            for (int i = 0; i < 8; i++) Verify(rows, "grouped", "Spread");
            before = calls;
            after = injection;
            Refuse<InvalidDataException>(() => stream.Run(rows, out _));
            after = null;
            Refuse<InvalidOperationException>(() => stream.Run(rows, out _));
            Check(calls == before + 1, "Silently retried disagreement");
        }
        stream = New();
        after = cells => Refuse<InvalidOperationException>(() => stream.Run(rows, out _));
        Train(rows, "Spread");
        after = null;
        Verify(rows, "device", "Spread");

        // Retest after enough batches. The same component can stop
        // preferring the device without changing its code or input.
        for (int j = 1; j < 64; j++) Verify(rows, "device", "Spread");
        cost = 2000;
        for (int j = 0; j < 6; j++) Verify(rows, "compare", "Spread");
        Verify(rows, "grouped", "Spread");
        stream = New();
        cost = 900;
        Train(rows, "Spread");
        Verify(rows, "grouped", "Spread");
        stream = New();
        cost = 100;
        clock.Cpu = 10;
        before = calls;
        for (int i = 0; i < 100; i++) Verify(rows, "grouped", "Spread");
        Check(calls == before, "Tiny CPU work caused device setup");
        Console.WriteLine($"PASS {checks} typed placement and cancellation checks with {calls} controlled dispatches");
    }
}
