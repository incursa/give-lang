// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Acme;

try
{
    if (args.Length == 0)
    {
        Checks.Run();
        string[] route = [" München ", "東京", "", "München"];
        Dispatch(4, "pending", route);
        Dispatch(10, "13", route);
        return 0;
    }

    if (args.Length < 3 ||
        !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int units))
    {
        Console.Error.WriteLine("Usage: Dispatch UNITS RATE DESTINATION [DESTINATION ...]");
        return 1;
    }
    Dispatch(units, args[1], args[2..]);
    return 0;
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

static void Dispatch(int units, string rate, string[] labels)
{
    const int capacity = 6;
    int price = Shipping.Price(units, rate);
    int cartons = Shipping.Cartons(units, capacity);
    string[] stops = Shipping.Destinations(labels);
    byte[] manifest = Shipping.Manifest(0, [], labels);
    string route = Shipping.ReadManifest(manifest);

    string unitLabel = units == 1 ? "unit" : "units";
    string cartonLabel = cartons == 1 ? "carton" : "cartons";
    string stopLabel = stops.Length == 1 ? "stop" : "stops";
    Console.WriteLine($"Order of {units} {unitLabel} costs {price} credits and needs {cartons} {cartonLabel}.");
    Console.WriteLine($"Route with {stops.Length} {stopLabel} in {manifest.Length} UTF-8 bytes");
    Console.WriteLine(route);
}
