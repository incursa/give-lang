// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Acme;

namespace ClrInterop;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is not ([] or ["demo"] or ["test"]))
        {
            Console.Error.WriteLine("Usage: Consumer [demo|test]");
            return 1;
        }
        if (args is not ["test"]) await Demo();
        if (args is not ["demo"]) await Checks.Run().WaitAsync(TimeSpan.FromSeconds(60));
        return 0;
    }

    // A direct C# baseline with the same pricing rule and the same JSON parser.
    internal static int DirectPrice(int units, string json) =>
        units < 10 ? units * 12 : units * (RateJson.Parse(json) + 1);

    private static async Task Demo()
    {
        const string json = """{"rate":13}""";
        int direct = DirectPrice(10, json);
        int viaLibrary = Quotes.PriceJson(10, json, JsonRate: RateJson.Parse);
        Console.WriteLine($"JSON for 10 units    direct C# {direct}, generated PriceJson {viaLibrary}");

        await using var supplier = await LoopbackSupplier.StartAsync();
        var client = new RateClient(supplier.Client, TimeSpan.FromSeconds(5));
        var token = CancellationToken.None;
        int retail = await Quotes.Price(4, RateJson.Parse, client.Fetch, token);
        Console.WriteLine($"Retail for 4 units   {retail} credits, {supplier.Requests} HTTP requests");

        int baseline = DirectPrice(10, await client.Fetch(10, token));
        int bulk = await Quotes.Price(10, RateJson.Parse, client.Fetch, token);
        Console.WriteLine($"HTTP for 10 units    direct C# {baseline}, generated Price {bulk}");
        int before = supplier.Requests;
        int shared = await Quotes.Shared(10, RateJson.Parse, client.Fetch, token);
        Console.WriteLine($"Shared rate          {shared} credits for 10 and 11 units, {supplier.Requests - before} HTTP request");
    }
}
