// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Acme;
using Fetch = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<string>>;

namespace AsyncBench;

internal delegate Task<int> Call(Func<string, int> parse, Fetch fetch);

internal enum PathKind { Skipped, Single, Shared, Parallel, Serial }

internal sealed record Workload(PathKind Kind, int Result, int Reads, int Parses, Call Direct, Call Generated)
{
    public static readonly Workload[] All =
    [
        new(PathKind.Skipped, 48, 0, 0,
            (parse, fetch) => Price(4, parse, fetch),
            (parse, fetch) => Quotes.Price(4, parse, fetch, default)),
        new(PathKind.Single, 140, 1, 1,
            (parse, fetch) => Price(10, parse, fetch),
            (parse, fetch) => Quotes.Price(10, parse, fetch, default)),
        new(PathKind.Shared, 294, 1, 2,
            Shared, (parse, fetch) => Quotes.Shared(10, parse, fetch, default)),
        new(PathKind.Parallel, 24, 2, 2,
            Pair, (parse, fetch) => Quotes.Pair(10, 20, parse, fetch, default)),
        new(PathKind.Serial, 24, 2, 2,
            SerialPair, (parse, fetch) => Quotes.SerialPair(10, 20, parse, fetch, default))
    ];

    private static async Task<int> Price(int units, Func<string, int> parse, Fetch fetch)
    {
        if (units < 10) return units * 12;
        var json = await fetch(units, default).ConfigureAwait(false);
        return units * (parse(json) + 1);
    }

    private static async Task<int> Shared(Func<string, int> parse, Fetch fetch)
    {
        var json = await fetch(10, default).ConfigureAwait(false);
        return 10 * (parse(json) + 1) + 11 * (parse(json) + 1);
    }

    private static async Task<int> Rate(int units, Func<string, int> parse, Fetch fetch) =>
        parse(await fetch(units, default).ConfigureAwait(false));

    private static async Task<int> Pair(Func<string, int> parse, Fetch fetch)
    {
        var rates = await Task.WhenAll(Rate(10, parse, fetch), Rate(20, parse, fetch)).ConfigureAwait(false);
        return rates[0] + rates[1];
    }

    private static async Task<int> SerialPair(Func<string, int> parse, Fetch fetch)
    {
        int first = await Rate(10, parse, fetch).ConfigureAwait(false);
        int second = await Rate(20, parse, fetch).ConfigureAwait(false);
        return first + second;
    }
}
