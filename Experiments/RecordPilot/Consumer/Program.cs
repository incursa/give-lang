// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Pilot;

if (args is not ([] or ["demo"] or ["test"]))
{
    Console.Error.WriteLine("Expected demo or test, or omit to run both.");
    return 1;
}

if (args is not ["test"])
{
    await Demo(new Shipment("W1", 3));
    await Demo(new Shipment("W1", 3, 0));
    await Demo(new Shipment("W1", 2, 30_000));
    await Demo(new Shipment("W1", 0));
    await Demo(new Shipment("Offline", 1));
}
if (args is not ["demo"]) await Checks.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
return 0;

static async Task Demo(Shipment request)
{
    int reads = 0;
    string rate = request.OverrideCents?.ToString() ?? "absent";
    Console.Write($"{request.Zone} | parcels {request.Parcels} | override {rate} | ");
    try
    {
        var decision = await Delivery.OfferAsync(request, (zone, _) =>
        {
            reads++;
            return zone == "Offline" ? Task.FromException<int>(new IOException("supplier offline")) : Task.FromResult(125);
        });
        Console.Write(decision switch
        {
            Decision.Approved(var quote) => $"Approved for {quote.TotalCents} cents",
            Decision.Rejected(var reason, null) => $"Rejected ({reason})",
            Decision.Rejected(var reason, { } quote) => $"Rejected ({reason}) at {quote.TotalCents} cents",
            _ => throw new InvalidOperationException("Unexpected decision.")
        });
    }
    catch (IOException ex)
    {
        Console.Write($"Lookup failed ({ex.Message})");
    }
    Console.WriteLine($" | reads {reads}");
}
