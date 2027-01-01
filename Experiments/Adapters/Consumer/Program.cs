// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Shipping.Domain;
using Collection = Pickup.Domain;

var order = new OrderId(11);
var customer = new CustomerId(29);
#if SWAP_IDS
_ = new Shipment(customer, order, "W1", 3, null);
#endif
var request = new Shipment(order, customer, "W1", 3, null);
int reads = 0, passed = 0;
Task<int> Lookup(string zone, int account, CancellationToken token)
{
    reads++;
    Check(zone == "W1" && account == customer.Value, "both callback inputs");
    return Task.FromResult(125);
}

var standard = await Delivery.InvokeAsync(request, Lookup);
var free = await Delivery.InvokeAsync(request with { OverrideCents = 0 }, Lookup);
var limit = await Delivery.InvokeAsync(request with { OverrideCents = 20_000 }, Lookup);
Check(standard == new Decision.Approved(new Quote(request, 125, 375)), "standard price");
Check(!ReferenceEquals(((Decision.Approved)standard).Response.Request, request), "request reconstructed");
Check(free is Decision.Approved { Response: { Request.OverrideCents: 0, UnitCents: 0, TotalCents: 0 } }, "free override");
Check(limit is Decision.Rejected { Reason: Rejection.OverLimit, Response.TotalCents: 60_000 }, "policy");
Check(reads == 1, "one shared read, overrides skip lookup");
Console.WriteLine($"Quote v{Quote.Version}, order {order.Value}, customer {customer.Value}");
Console.WriteLine("Approved 375 cents with supplier rate. Approved 0 cents with explicit zero. Rejected 60000 cents over limit.");

Check(await Delivery.InvokeAsync(request, (_, _, _) => Task.FromResult(0)) is
    Decision.Approved { Response: { Request.OverrideCents: null, TotalCents: 0 } }, "absent with supplier zero");
Check(await Delivery.InvokeAsync(request with { Parcels = 10_000, OverrideCents = 100_000 }, Lookup) is
    Decision.Rejected { Response.TotalCents: 1_000_000_000 }, "largest permitted product");
foreach (var bad in new[]
{
    request with { Order = default }, request with { Customer = default }, request with { Zone = "A\nB" },
    request with { Zone = null! }, request with { Parcels = 0 }, request with { Parcels = 10_001 },
    request with { OverrideCents = -1 }, request with { OverrideCents = 100_001 }
})
    await Reject<ArgumentException>(() => Delivery.InvokeAsync(bad, Lookup));

await Reject<ArgumentNullException>(() => Delivery.InvokeAsync(request, null!));
await Reject<IOException>(() => Delivery.InvokeAsync(request, (_, _, _) => Task.FromException<int>(new IOException())));
await Reject<InvalidDataException>(() => Delivery.InvokeAsync(request, (_, _, _) => null!));
await Reject<InvalidDataException>(() => Delivery.InvokeAsync(request, (_, _, _) => Task.FromResult(100_001)));
await Reject<OperationCanceledException>(() => Delivery.InvokeAsync(request, Lookup, new CancellationToken(true)));
Check(reads == 1, "no read for invalid requests or canceled calls");
using var cancel = new CancellationTokenSource();
var canceled = Delivery.InvokeAsync(request, (_, _, token) =>
{
    Check(token == cancel.Token, "caller token forwarded");
    cancel.Cancel();
    return Task.FromCanceled<int>(token);
}, cancel.Token);
await Reject<OperationCanceledException>(() => canceled);
Check(canceled.IsCanceled, "provider cancellation propagated");

// Mutate the wire result directly to test guards that the real library should never violate.
string[] valid = ["1", "0", "11", "29", "W1", "3", "0", "0", "125", "375"];
Check(Delivery.Decode(request, valid) == standard, "wire contract");
foreach (var (index, replacement) in new (int, string)[]
{
    (0, "2"), (1, "5"), (2, "29"), (3, "11"), (4, "W2"), (5, "03"), (6, "2"),
    (6, "1"), (7, "1"), (8, "100001"), (8, "-1"), (9, "374"), (9, "+375"), (9, "2147483648")
})
{
    var cells = (string[])valid.Clone();
    cells[index] = replacement;
    await Reject<InvalidDataException>(() => Task.FromResult(Delivery.Decode(request, cells)));
}
await Reject<InvalidDataException>(() => Task.FromResult(Delivery.Decode(request, valid[..^1])));
valid[6] = "1";
await Reject<InvalidDataException>(() => Task.FromResult(Delivery.Decode(request with { OverrideCents = 0 }, valid)));
var booking = new Collection.Booking(7, "North");
Check(Collection.Locker.Invoke(booking, n => n + 1) ==
    new Collection.Decision.Approved(new Collection.Assignment(booking, 8, "North")), "synchronous collection");
Check(Collection.Locker.Invoke(booking, _ => 0) is
    Collection.Decision.Rejected { Reason: Collection.Rejection.Unavailable }, "distinct rejection mapping");
await Reject<InvalidDataException>(() => Task.FromResult(Collection.Locker.Invoke(booking, _ => 100)));
Console.WriteLine($"{passed} consumer checks passed.");

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    passed++;
}

async Task Reject<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T) { passed++; return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
