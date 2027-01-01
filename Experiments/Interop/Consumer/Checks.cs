// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Acme;

internal static class Checks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action call, string message)
    {
        try { call(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        // Named arguments also check the metadata that the C# compiler reads.
        Require(Shipping.Price(rate: "pending", units: 4) == 48, "Retail demanded a bulk rate");
        Require(Shipping.Price(9, "013") == 108, "Retail parsed a noncanonical rate");
        Require(Shipping.Price(10, "13") == 140, "Bulk handling or boundary changed");
        Reject(() => Shipping.Price(10, "pending"), "Bulk ignored a missing rate");
        Reject(() => Shipping.Price(10, "013"), "Bulk accepted a noncanonical rate");
        Reject(() => Shipping.Price(4, null!), "Null argument escaped entry validation");
        Reject(() => Shipping.Price(4, "\ud800"), "Malformed UTF-16 escaped entry validation");

        Require(Shipping.Price(int.MaxValue, "1") == -2, "Product did not wrap as Int32");
        Require(Shipping.Cartons(0, 6) == 0 && Shipping.Cartons(12, 6) == 2 &&
            Shipping.Cartons(13, 6) == 3 && Shipping.Cartons(int.MaxValue, 2) == 1_073_741_824,
            "Incorrect full or partial carton count");
        Reject(() => Shipping.Cartons(1, 0), "Zero capacity accepted");

        string[] labels = ["  Oslo ", "", "東京", "Oslo", "  ", "Zürich"];
        string[] original = [.. labels];
        string[] stops = Shipping.Destinations(labels);
        Require(stops.SequenceEqual(["Oslo", "東京", "Zürich"]), "Lost order or duplicate handling");
        stops[0] = "Changed";
        Require(labels.SequenceEqual(original), "Changed the caller's labels");

        const string route = "Oslo\n東京\nZürich";
        byte[] payload = Shipping.Manifest(reuse: 0, saved: [], labels: labels);
        Require(payload.SequenceEqual(Encoding.UTF8.GetBytes(route)) &&
            Shipping.ReadManifest(payload) == route, "Manifest encoding changed");

        // This branch returns a parameter directly. The public boundary must copy it.
        byte[] reprint = Shipping.Manifest(1, payload, ["Ignored"]);
        Require(reprint.SequenceEqual(payload) && !ReferenceEquals(reprint, payload), "Aliased a saved manifest");
        payload[0] = 0;
        Require(Shipping.ReadManifest(reprint) == route, "Caller mutation changed the reprint");
        Reject(() => Shipping.Manifest(0, null!, labels), "Ignored null byte array");
        Reject(() => Shipping.Manifest(1, reprint, [null!]), "Ignored null destination");
        Reject(() => Shipping.ReadManifest([0xff]), "Accepted malformed UTF-8");
        Console.WriteLine("PASS direct C# calls, deferred rates, carton math, Unicode and independent array results");
    }
}
