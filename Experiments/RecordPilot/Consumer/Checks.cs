// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Pilot;

internal static class Checks
{
    public static async Task RunAsync()
    {
        int passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Failed {name}.");
            passed++;
        }

        async Task ExpectFault<T>(Func<Task> attempt, string name) where T : Exception
        {
            try { await attempt(); }
            catch (T) { passed++; return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name} for {name}.");
        }

        int reads = 0;
        Task<int> Lookup(string zone, CancellationToken token)
        {
            reads++;
            Check(zone == "W1", "zone passed through CIL");
            return Task.FromResult(125);
        }

        var shipment = new Shipment("W1", 3);
        var approved = await Delivery.OfferAsync(shipment, Lookup);
        Check(approved == new Decision.Approved(new Quote(shipment, 125, 375)), "absent override");
        Check(!ReferenceEquals(((Decision.Approved)approved).Quote.Shipment, shipment), "record reconstructed");
        Check(reads == 1, "one shared rate read");

        foreach (int value in new[] { 0, 125 })
        {
            var supplied = shipment with { OverrideCents = value };
            Check(await Delivery.OfferAsync(supplied, Lookup) == new Decision.Approved(new Quote(supplied, value, 3 * value)),
                "present override, including zero");
        }
        Check(await Delivery.OfferAsync(shipment, (_, _) => Task.FromResult(0)) ==
            new Decision.Approved(new Quote(shipment, 0, 0)), "supplier zero keeps absent marker");
        Check(await Delivery.OfferAsync(new("W1", 1, 50_000), Lookup) is Decision.Approved,
            "policy threshold inclusive");
        var over = new Shipment("W1", 1, 50_001);
        Check(await Delivery.OfferAsync(over, Lookup) ==
            new Decision.Rejected(Rejection.OverLimit, new Quote(over, 50_001, 50_001)), "policy rejection with quote");
        Check(await Delivery.OfferAsync(new("W1", 10_000, 100_000), Lookup)
            is Decision.Rejected { Quote.TotalCents: 1_000_000_000 }, "largest safe product");

        (Shipment? Input, Rejection Reason)[] invalid =
        [
            (null, Rejection.MissingShipment), (new(null!, 1), Rejection.InvalidZone),
            (new("", 1), Rejection.InvalidZone), (new("W\n1", 1), Rejection.InvalidZone),
            (new(new string('Z', 33), 1), Rejection.InvalidZone), (new("W1", 0), Rejection.InvalidQuantity),
            (new("W1", 10_001), Rejection.InvalidQuantity), (new("W1", 1, -1), Rejection.InvalidOverride),
            (new("W1", 1, 100_001), Rejection.InvalidOverride)
        ];
        foreach (var (input, reason) in invalid)
            Check(await Delivery.OfferAsync(input, Lookup) == new Decision.Rejected(reason), reason.ToString());
        Check(reads == 1, "overrides and invalid requests perform no lookup");

        // Reuse the same request on two simultaneous calls. Each invocation
        // must own its provider and its shared rate slot.
        var deferred = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Delivery.OfferAsync(shipment, (_, _) => deferred.Task);
        var second = await Delivery.OfferAsync(shipment, (_, _) => Task.FromResult(200));
        Check(!first.IsCompleted && second is Decision.Approved { Quote.TotalCents: 600 }, "independent invocation");
        deferred.SetResult(75);
        Check(await first is Decision.Approved { Quote.TotalCents: 225 }, "isolated provider result");

        await ExpectFault<ArgumentNullException>(() => Delivery.OfferAsync(shipment, null!), "missing provider");
        await ExpectFault<IOException>(() => Delivery.OfferAsync(shipment, (_, _) => throw new IOException()), "sync failure");
        await ExpectFault<TimeoutException>(() => Delivery.OfferAsync(shipment, (_, _) => Task.FromException<int>(new TimeoutException())),
            "failed task");
        await ExpectFault<InvalidDataException>(() => Delivery.OfferAsync(shipment, (_, _) => null!), "null task");
        foreach (int invalidRate in new[] { -1, 100_001 })
            await ExpectFault<InvalidDataException>(() => Delivery.OfferAsync(shipment, (_, _) => Task.FromResult(invalidRate)),
                "bad supplier data");

        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Delivery.OfferAsync(shipment, async (_, token) =>
        {
            started.SetResult(token);
            await Task.Delay(Timeout.Infinite, token);
            return 100;
        }, cancel.Token);
        Check(await started.Task == cancel.Token, "caller token forwarded");
        cancel.Cancel();
        await ExpectFault<OperationCanceledException>(() => pending, "read cancellation");
        Check(pending.IsCanceled, "task canceled");
        await ExpectFault<OperationCanceledException>(() => Delivery.OfferAsync(shipment, Lookup, cancel.Token), "pre-canceled");
        Check(reads == 1, "pre-canceled request performs no read");

        string[][] malformed =
        [
            [], ["2", "W1", "3", "0", "125", "375"], ["0", "W1", "3", "2", "125", "375"],
            ["0", "W1", "03", "0", "125", "375"], ["1", "E1", "3", "0", "125", "375"],
            ["0", "W1", "3", "1", "0", "0"], ["0", "W1", "3", "0", "125", "376"]
        ];
        foreach (var cells in malformed)
            await ExpectFault<InvalidDataException>(() => Task.FromResult(Delivery.Decode(shipment, cells)), "invalid receipt");

        Console.WriteLine($"{passed} record checks passed.");
    }
}
