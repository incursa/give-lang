// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    [GiveRecord("Sales.Line")]
    private readonly record struct Line(int Store, int Receipt, int Quantity, int Cents);
    [GiveRecord("Sales.Daily")]
    private readonly record struct Daily(int Lines, int Units, int Amount, int Largest);

    private static Daily[] Totals(Line[] data)
    {
        var answer = new Daily[16];
        foreach (var item in data)
        {
            int cost = item.Quantity * item.Cents;
            var prior = answer[item.Store];
            answer[item.Store] = new(prior.Lines + 1, prior.Units + item.Quantity, prior.Amount + cost,
                Math.Max(prior.Largest, cost));
        }
        return answer;
    }

    private static void GroupedRecovery(GiveComponent<Line[], Daily[]> sales, OpenClDevice? device)
    {
        Line[] input = [new(3, 1, -2, 20), new(3, 2, 4, 80), new(6, 3, 1, -8)];
        Line[] original = [.. input];
        var expected = Totals(original);
        int calls = 0;
        int[] Lose(GroupedRows proof, int[] columns, int rows, CancellationToken token)
        {
            calls++;
            if (device != null)
            {
                var readback = device.Group(proof, columns, rows, token);
                Check(readback.Length == 64, "Incomplete physical grouped readback.");
            }
            // A failed implementation can leave its private staging area
            // unusable. Recovery must read the original detached input.
            Array.Fill(columns, int.MaxValue);
            throw new GroupedDeviceUnavailableException("injected grouped readback loss");
        }

        var answer = sales.RunWithDevice(input, Lose, GroupedDeviceMode.Automatic, out var fallback);
        Check(fallback.Path == "cpu-fallback" && answer.SequenceEqual(expected) && input.SequenceEqual(original) &&
            calls == 1, "Grouped fallback repeated work or observed partially overwritten columns.");
        foreach (var mode in new[] { GroupedDeviceMode.Required, GroupedDeviceMode.Compare })
            Throws<GroupedDeviceUnavailableException>(() => sales.RunWithDevice(input, Lose, mode, out _));
        Check(calls == 3, "An explicit grouped invocation replayed the submission.");

        using var stop = new CancellationTokenSource();
        var canceled = Throws<OperationCanceledException>(() => sales.RunWithDevice(input, (_, _, _, _) =>
        {
            calls++;
            stop.Cancel();
            throw new GroupedDeviceUnavailableException("canceled grouped readback");
        }, GroupedDeviceMode.Automatic, out _, token: stop.Token));
        Check(canceled.CancellationToken == stop.Token && calls == 4, "Grouped outage hid cancellation.");

        foreach (var failure in new Exception[] { new InvalidDataException("invalid result"),
            new OutOfMemoryException("host allocation"), new IOException("unconfirmed drain") })
        {
            var observed = Throws<Exception>(() => sales.RunWithDevice(input,
                (_, _, _, _) => { calls++; throw failure; }, GroupedDeviceMode.Automatic, out _));
            Check(ReferenceEquals(observed, failure), "Grouped fallback concealed a host failure.");
        }
        Check(calls == 7 && sales.RunChecked(input).SequenceEqual(expected),
            "Failed grouped calls changed the baseline or resubmitted work.");
    }

    private static void Grouped(bool physical)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sales.gv"));
        static GiveComponent<Line[], Daily[]> BindSales(string text) =>
            GivePackage.BindComponent<Line[], Daily[]>("Sales.Close", [new SourceText(text, "Sales.gv")]);
        var sales = BindSales(source);
        using var device = new OpenClDevice();
        GroupedRecovery(sales, physical ? device : null);
        Line[] signed = [new(1, 0, -7, 21), new(1, 2, 5, 4), new(6, 1, 6, -5)];
        Line[] spread = [new(1, 0, 1, int.MaxValue), new(2, 0, 1, int.MaxValue)];
        Line[] minimum = [new(3, 0, int.MinValue, 1)];
        foreach (var batch in new[] { signed, minimum, spread, Array.Empty<Line>(), signed })
        {
            var expected = Totals(batch);
            Check(sales.RunChecked(batch).SequenceEqual(expected) && sales.Run(batch, out var cpu).SequenceEqual(expected)
                && cpu.Path == "grouped", "Signed grouped CPU baseline.");
            if (physical)
            {
                var actual = sales.RunWithDevice(batch, device.Group, GroupedDeviceMode.Compare, out var path);
                Check(path.Path == "compare" && actual.SequenceEqual(expected), "Grouped device disagreement.");
            }
        }

        // The same signed inputs can have unsafe partial sums even though
        // every left-to-right addition fits. Reject those before staging.
        static int[] Forbidden(GroupedRows proof, int[] columns, int rows, CancellationToken token) =>
            throw new Exception("Unproved work reached a device.");
        Line[] unsafeSum = [new(0, 0, 1, 1), new(0, 0, -1, 1), new(0, 0, int.MaxValue, 1)];
        Line[] unsafeProduct = [new(0, 0, int.MaxValue, 0), new(1, 0, 0, int.MaxValue)];
        foreach (var batch in new[] { unsafeSum, unsafeProduct })
        {
            var actual = sales.RunWithDevice(batch, Forbidden, GroupedDeviceMode.Automatic, out var path);
            Check(path.Path == "prepared" && actual.SequenceEqual(Totals(batch)), "Regrouped a fallible intermediate.");
            Throws<NotSupportedException>(() => sales.RunWithDevice(batch, Forbidden, GroupedDeviceMode.Required, out _));
        }
        Throws<OverflowException>(() => sales.RunWithDevice([new(0, 1, int.MaxValue, 2)], Forbidden,
            GroupedDeviceMode.Automatic, out _));
        Throws<IterationLimitException>(() => sales.RunWithDevice(signed, Forbidden,
            GroupedDeviceMode.Automatic, out _, iterations: new(16)));
        var cross = BindSales(source.Replace("day.amount + cost", "day.units + cost"));
        var ordinary = cross.RunWithDevice(signed, Forbidden, GroupedDeviceMode.Automatic, out var fallback);
        Check(fallback.Path == "prepared" && ordinary.SequenceEqual(cross.RunChecked(signed)), "Cross-field dependency lost.");
        Throws<NotSupportedException>(() => cross.RunWithDevice(signed, Forbidden, GroupedDeviceMode.Compare, out _));

        sales.Run(spread, out var proofRun);
        var proof = proofRun.Reduction!;
        Check(proof.MaximumRowsPerKey == 1 && proof.Reads is [0, 2, 3], "Expected a per-destination proof.");
        // Both of these must fail before the optional native loader opens.
        using (var unopened = new OpenClDevice())
        {
            Throws<InvalidDataException>(() => unopened.Group(proof, [1, 1, 1, 1, int.MaxValue, int.MaxValue], 2, default));
            Throws<InvalidDataException>(() => unopened.Group(proof, [1, 2, 2, 1, int.MaxValue, int.MaxValue], 2, default));
            Throws<InvalidDataException>(() => unopened.Group(proof, [1, 2], 2, default));
            Check(unopened.Description == null, "Invalid input reached native staging.");
        }
        var series = sales.CreateBatchRunner(Forbidden);
        foreach (var (length, stride, pattern) in new[] { (255, 1, "Small"), (256, 0, "Single"),
            (256, 1, "Spread"), (256, 4, "Few"), (511, 0, "Single") })
        {
            var data = Enumerable.Range(0, length).Select(i => new Line(i * stride % 16, i, i % 31 - 15, i % 19)).ToArray();
            var expected = Totals(data);
            var result = series.Run(data, out var run);
            Check(run.Placement == pattern && result.SequenceEqual(expected), "Batch key distribution or size was stale.");
            if (physical)
                Check(sales.RunWithDevice(data, device.Group, GroupedDeviceMode.Required, out _).SequenceEqual(expected),
                    "Device reused stale group sums.");
        }

        foreach (string cost in new[] { "(line.quantity * line.cents) / 3 + line.quantity % 5",
            "((line.quantity & 31) ^ (line.cents & 15)) | 4" })
        {
            var variant = BindSales(source.Replace("cost > day.largest", "cost < day.largest")
                .Replace("line.quantity * line.cents;", cost + ";"));
            var expected = variant.RunChecked(signed);
            var actual = variant.Run(signed, out var run);
            Check(actual.SequenceEqual(expected) && run.Reduction?.Fields[3].Operation == "min", "Signed minimum seed.");
            if (physical)
                Check(variant.RunWithDevice(signed, device.Group, GroupedDeviceMode.Compare, out _).SequenceEqual(expected),
                    "Signed arithmetic or zero seed differed.");
        }
        if (physical) Console.WriteLine($"Typed grouped reductions matched on {device.Description}.");
    }
}
