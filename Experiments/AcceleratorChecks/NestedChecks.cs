// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    [GiveRecord("Ledger.Reading")]
    private readonly record struct Reading(int Code, int Units, int Rate);
    [GiveRecord("Ledger.Movement")]
    private readonly record struct Movement(Reading Received, int Ticket, Reading Sent);
    [GiveRecord("Ledger.Band")]
    private readonly record struct Band(int Total, int Least, int Greatest);
    [GiveRecord("Ledger.Balance")]
    private readonly record struct Balance(Band Inbound, Band Outbound, int Count);

    private const string LedgerSource = """
        namespace Ledger;

        public record Reading { int code; int units; int rate; }
        public record Movement { Reading received; int ticket; Reading sent; }
        public record Band { int total; int least; int greatest; }
        public record Balance { Band inbound; Band outbound; int count; }

        private Band Update(Band prior, Reading reading) {
            var value = reading.units * reading.rate;
            var low = if (value < prior.least) { value } else { prior.least };
            var high = if (value > prior.greatest) { value } else { prior.greatest };
            return Band(prior.total + value, low, high);
        }

        private Balance Post(Balance prior, Movement row) {
            return Balance(Update(prior.inbound, row.received),
                Update(prior.outbound, row.sent), prior.count + 1);
        }

        public Balance[] Close(Movement[] movements) {
            var buckets = Balance[]();
            for (var i = 0; i < 8; i++) {
                buckets = Append(buckets, Balance(Band(0, 0, 0), Band(0, 0, 0), 0));
            }
            foreach (var movement in movements) {
                var key = movement.received.code & 7;
                buckets = ReplaceAt(buckets, key, Post(buckets[key], movement));
            }
            return buckets;
        }
        """;

    private static GiveComponent<Movement[], Balance[]> BindLedger(string source) =>
        GivePackage.BindComponent<Movement[], Balance[]>("Ledger.Close", [new SourceText(source, "Ledger.gv")]);

    private static Balance[] Balances(Movement[] rows, bool swap = false)
    {
        static Band Combine(Band prior, Reading value)
        {
            int cost = checked(value.Units * value.Rate);
            return new(checked(prior.Total + cost), Math.Min(prior.Least, cost), Math.Max(prior.Greatest, cost));
        }

        var result = new Balance[8];
        foreach (var row in rows)
        {
            ref var prior = ref result[row.Received.Code & 7];
            prior = new(Combine(prior.Inbound, swap ? row.Sent : row.Received),
                Combine(prior.Outbound, swap ? row.Received : row.Sent), prior.Count + 1);
        }
        return result;
    }

    private static int[] Cells(Balance[] rows) =>
        [.. rows.SelectMany(r => new[] { r.Inbound.Total, r.Inbound.Least, r.Inbound.Greatest,
            r.Outbound.Total, r.Outbound.Least, r.Outbound.Greatest, r.Count })];

    private static int[] Columns(Movement[] rows) =>
        [.. rows.Select(r => r.Received.Code), .. rows.Select(r => r.Received.Units), .. rows.Select(r => r.Received.Rate),
            .. rows.Select(r => r.Sent.Units), .. rows.Select(r => r.Sent.Rate)];

    private static GroupedRows LedgerBatch(GiveComponent<Movement[], Balance[]> ledger,
        Movement[] rows, OpenClDevice? device, bool swap = false)
    {
        var original = rows.ToArray();
        var expected = Balances(original, swap);
        var actual = ledger.Run(rows, out var run);
        Check(run.Path == "grouped" && actual.SequenceEqual(expected),
            ledger.ReductionRefusal ?? "Grouped CPU results differ for nested records.");
        if (rows.Length <= 16)
            Check(ledger.RunChecked(rows).SequenceEqual(expected), "Checked evaluator disagreed with the ledger.");
        var proof = run.Reduction!;
        Check(proof.Groups == 8 && proof.Reads is [0, 1, 2, 5, 6] &&
            proof.Input!.LeafPath(2) == "received.rate" && proof.Input.LeafPath(6) == "sent.rate",
            "Repeated input records must keep distinct columns and omit unused fields.");
        Check(proof.Fields.Select(f => f.Operation).SequenceEqual(["sum", "min", "max", "sum", "min", "max", "sum"]) &&
            proof.Result!.LeafPath(1) == "inbound.least" && proof.Result.LeafPath(5) == "outbound.greatest",
            "Nested accumulator operation or order changed.");

        int attempts = 0;
        int[] Compute(GroupedRows p, int[] data, int count, CancellationToken token)
        {
            attempts++;
            Check(count == rows.Length && data.SequenceEqual(Columns(original)), "Incorrect staged column order.");
            if (device != null) return device.Group(p, data, count, token);

            p.ValidateColumns(data, count, token);
            var copy = new Movement[count];
            for (int i = 0; i < count; i++)
                copy[i] = new(new(data[i], data[count + i], data[2 * count + i]), 0,
                    new(0, data[3 * count + i], data[4 * count + i]));
            return Cells(Balances(copy, swap));
        }

        var result = ledger.RunWithDevice(rows, Compute, GroupedDeviceMode.Compare, out var compared);
        Check(attempts == 1 && compared.Path == "compare" && result.SequenceEqual(expected) && rows.SequenceEqual(original),
            "A nested batch was skipped, submitted twice, mutated or assembled incorrectly.");
        return proof;
    }

    private static void LedgerLimits(GiveComponent<Movement[], Balance[]> ledger, Movement[] safe, OpenClDevice? device)
    {
        Movement[] spread =
        [
            new(new(0, int.MaxValue, 1), 2, new(8, int.MinValue, 1)),
            new(new(9, int.MaxValue, 1), 3, new(7, int.MinValue, 1))
        ];
        var proof = LedgerBatch(ledger, spread, device);
        Check(proof.MaximumRowsPerKey == 1, "Expected a proof for one row per masked key.");
        using var unopened = new OpenClDevice();
        var collision = Columns(spread);
        collision[1] = 8; // A distinct code, but the same masked key as zero.
        Throws<InvalidDataException>(() => unopened.Group(proof, collision, 2, default), "rows per key");
        var widened = Columns(spread);
        widened[^1] = 2; // Rate in the second nested reading.
        Throws<InvalidDataException>(() => unopened.Group(proof, widened, 2, default), "Input field 6");
        Check(unopened.Description == null, "Unproved nested values reached OpenCL.");

        static int[] Forbidden(GroupedRows proof, int[] columns, int count, CancellationToken token) =>
            throw new InvalidOperationException("Unproved nested batch reached a device.");

        // Source order fits. Regrouping the positive terms first would overflow.
        Movement[] risky = [new(default, 0, new(0, int.MaxValue, 1)), new(default, 1, new(0, -1, 1)),
            new(default, 2, new(0, 1, 1))];
        var prepared = ledger.RunWithDevice(risky, Forbidden, GroupedDeviceMode.Automatic, out var ordinary);
        Check(ordinary.Path == "prepared" && prepared.SequenceEqual(Balances(risky)),
            "An unsafe nested partial sum was regrouped.");
        Throws<NotSupportedException>(() => ledger.RunWithDevice(risky, Forbidden, GroupedDeviceMode.Required, out _));
        Throws<OverflowException>(() => ledger.RunWithDevice([risky[0], risky[2]], Forbidden,
            GroupedDeviceMode.Automatic, out _));
        Throws<IterationLimitException>(() => ledger.RunWithDevice(risky, Forbidden, GroupedDeviceMode.Automatic,
            out _, iterations: new(8 + risky.Length - 1)));

        var cross = BindLedger(LedgerSource.Replace("Update(prior.inbound", "Update(prior.outbound"));
        var checkedRows = cross.RunChecked(safe);
        var result = cross.RunWithDevice(safe, Forbidden, GroupedDeviceMode.Automatic, out var fallback);
        Check(fallback.Path == "prepared" && result.SequenceEqual(checkedRows) && !result.SequenceEqual(Balances(safe)),
            "Reading a sibling accumulator changed the checked result.");
        Throws<NotSupportedException>(() => cross.RunWithDevice(safe, Forbidden, GroupedDeviceMode.Compare, out _));
    }

    private static void LedgerRecovery(GiveComponent<Movement[], Balance[]> ledger, Movement[] rows, OpenClDevice? device)
    {
        var original = rows.ToArray();
        var expected = Balances(original);
        int attempts = 0;
        int[] Lose(GroupedRows proof, int[] data, int count, CancellationToken token)
        {
            attempts++;
            if (device != null)
                Check(device.Group(proof, data, count, token).SequenceEqual(Cells(expected)),
                    "Wrong nested values before the injected outage.");
            Array.Fill(data, int.MinValue);
            throw new GroupedDeviceUnavailableException("Lost nested readback");
        }
        var result = ledger.RunWithDevice(rows, Lose, GroupedDeviceMode.Automatic, out var failure);
        Check(failure.Path == "cpu-fallback" && attempts == 1 && result.SequenceEqual(expected) &&
            rows.SequenceEqual(original), "Nested fallback read damaged staging or retried the device.");

        // A complete table can still associate valid cells with the wrong key.
        var table = Cells(expected);
        var wrong = table.ToArray();
        const int width = 7, first = 5 * width, second = 6 * width;
        for (int i = 0; i < width; i++)
            (wrong[first + i], wrong[second + i]) = (table[second + i], table[first + i]);
        Throws<InvalidDataException>(() => ledger.RunWithDevice(rows, (_, _, _, _) => wrong,
            GroupedDeviceMode.Compare, out _), "disagree");
        Throws<InvalidDataException>(() => ledger.RunWithDevice(rows, (_, _, _, _) => table[..^1],
            GroupedDeviceMode.Automatic, out _), "output size");
        table[4] = 1; // A minimum with a zero seed cannot be positive.
        Throws<InvalidDataException>(() => ledger.RunWithDevice(rows, (_, _, _, _) => table,
            GroupedDeviceMode.Automatic, out _), "proved bounds");
    }

    private static void Nested(bool physical)
    {
        var ledger = BindLedger(LedgerSource);
        Movement[] sample =
        [
            new(new(6, -7, 2), int.MaxValue, new(1, 3, 8)),
            new(new(-2, 4, 5), int.MinValue, new(0, 2, -5)),
            new(new(5, 1, 23), -11, new(6, 1, 2))
        ];
        var swapped = BindLedger(LedgerSource.Replace("prior.inbound, row.received", "prior.inbound, row.sent")
            .Replace("prior.outbound, row.sent", "prior.outbound, row.received"));
        Check(!Balances(sample).SequenceEqual(Balances(sample, true)), "The fixture must distinguish both fields.");
        using var device = physical ? new OpenClDevice() : null;
        LedgerBatch(ledger, sample, device);
        LedgerBatch(swapped, sample, device, true);
        LedgerBatch(ledger, [], device);
        LedgerBatch(ledger, sample, device);
        foreach (int stride in new[] { 1, 8, 2 })
        {
            var rows = Enumerable.Range(0, 4099).Select(i => new Movement(
                new(i * stride - 9, i % 11 - 5, i % 19), i, new(~i, i % 17 - 8, i % 23 - 6))).ToArray();
            LedgerBatch(ledger, rows, device);
        }
        LedgerLimits(ledger, sample, device);
        LedgerRecovery(ledger, sample, device);
        LedgerBatch(ledger, sample, device);
        Console.WriteLine($"Nested signed reductions matched on {device?.Description ?? "the portable device substitute"}.");
    }
}
