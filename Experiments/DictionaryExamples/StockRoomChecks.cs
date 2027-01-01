// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("StockRooms.Supply")] private sealed record Supply(int Product, int Units);
    [GiveRecord("StockRooms.Pick")] private sealed record Pick(int Product, int Quantity, int Ticket);
    [GiveRecord("StockRooms.Station")] private sealed record Station(Supply[] Supplies, Pick[] Picks);
    [GiveRecord("StockRooms.Request")] private sealed record StockRequest(int[] Pool, Station[] Stations);
    [GiveRecord("StockRooms.Stock")] private sealed record Stock(int Units, int[] Tickets);
    [GiveRecord("StockRooms.Remainder")] private sealed record Remainder(Stock[] Local);
    [GiveRecord("StockRooms.Report")] private sealed record StockReport(Stock[] Before, Remainder[] Stations, Stock[] After);

    private static void StockRooms(SourceText source, GiveModule library)
    {
        var app = Source("StockRooms");
        var module = GiveModule.CreateWithImports("StockRooms", [app], [library], new());
        var changed = GiveModule.Create("Give.SlotMaps", [new(source.Text + "\n", source.Path)]);
        Reject<InvalidDataException>(() => GiveModule.ReadMany([Pin(module), Pin(changed)], new()), "Stale pin");
        var pins = GiveModule.ReadMany([Pin(library)], new());
        const string entry = "StockRooms.Allocate";
        var direct = GivePackage.BindComponent<StockRequest, StockReport>(entry, [app, source]);
        var pinned = GivePackage.BindComponent<StockRequest, StockReport>(entry, [app], pins);
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(StockRequest request)
            {
                var result = strict ? component.RunChecked(request) : component.Run(request);
                var shared = request.Pool.Select(units => new Stock(units, [])).ToArray();
                void Same(Stock[] expected, Stock[] actual) =>
                    Check(expected.Length == actual.Length && actual.Zip(expected).All(pair =>
                        pair.First.Units == pair.Second.Units && pair.First.Tickets.SequenceEqual(pair.Second.Tickets)),
                        "Stock quantity or ticket order changed");
                Same(shared, result.Before);
                Check(result.Stations.Length == request.Stations.Length, "Station count");
                for (int i = 0; i < request.Stations.Length; i++)
                {
                    var station = request.Stations[i];
                    var own = station.Supplies.ToDictionary(s => s.Product, s => new Stock(s.Units, []));
                    foreach (var pick in station.Picks)
                    {
                        int product = pick.Product;
                        var old = own.GetValueOrDefault(product, shared[product]);
                        var next = new Stock(old.Units - pick.Quantity, [.. old.Tickets, pick.Ticket]);
                        if (own.ContainsKey(product)) own[product] = next;
                        else shared[product] = next;
                    }
                    Same(station.Supplies.Select(s => own[s.Product]).ToArray(), result.Stations[i].Local);
                }
                Same(shared, result.After);
            }

            Compare(new([], []));
            Compare(new([10, 20],
            [
                new([new(0, 3)], [new(0, 2, 101), new(1, 7, 102)]),
                new([new(1, 5)], [new(0, 4, 103), new(1, 5, 104)]),
                new([], [new(0, 6, 105), new(1, 13, 106)])
            ]));
            var random = new Random(814);
            foreach (int width in new[] { 1, 5, 32, 65 })
            {
                var stations = new List<Station>();
                for (int round = 0; round < 7; round++)
                {
                    int[] ids = Enumerable.Range(0, width).ToArray();
                    random.Shuffle(ids);
                    var supplies = ids.Take(random.Next(width + 1)).Select(i => new Supply(i, 10)).ToArray();
                    var picks = ids.Select(i => new Pick(i, random.Next(1, 10), round * width + i)).ToArray();
                    stations.Add(new(supplies, picks));
                }
                Compare(new(Enumerable.Repeat(70, width).ToArray(), [.. stations]));
            }

            void Invalid(StockRequest request, ScalarFailure failure = ScalarFailure.Contract)
            {
                var result = component.TryRun(request, strict);
                Check(result is ScalarResult<StockReport>.Failure error && error.Kind == failure,
                    $"Expected {failure}, got {result}");
            }
            Invalid(new([-1], []));
            Invalid(new([1], [new([new(0, -1)], [])]));
            Invalid(new([1], [new([new(0, 2), new(0, 3)], [])]));
            foreach (int n in new[] { int.MinValue, 0, 2, int.MaxValue })
                Invalid(new([1], [new([], [new(0, n, 1)])]));
            foreach (int key in new[] { int.MinValue, -1, 1, int.MaxValue })
            {
                Invalid(new([1], [new([new(key, 3)], [])]), ScalarFailure.Bounds);
                Invalid(new([1], [new([], [new(key, 1, 0)])]), ScalarFailure.Bounds);
            }
            // A single pooled unit cannot be spent at two different stations.
            Invalid(new([1], [new([], [new(0, 1, 1)]), new([], [new(0, 1, 2)])]));
        }
    }
}
