// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Freight;

// The application owns the provider. Its local table keeps this sample offline.
int lookups = 0;
Task<int> Lookup(string zone, CancellationToken cancellation)
{
    cancellation.ThrowIfCancellationRequested();
    lookups++;
    return Task.FromResult(zone switch
    {
        "local" => 450,
        "regional" => 800,
        _ => throw new ArgumentException($"Unknown delivery zone '{zone}'.")
    });
}

var pickup = await Tariff.Charge(0, "pickup", Lookup, CancellationToken.None);
var delivery = await Tariff.Charge(3, "local", Lookup, CancellationToken.None);
Console.WriteLine($"Pickup {pickup} cents, delivery {delivery} cents, supplier calls {lookups}");
