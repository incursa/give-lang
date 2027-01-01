// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("Packing.Rate")] private sealed record Rate(string Item, int Cents);
    [GiveRecord("Packing.Line")] private sealed record Line(string Item, int Quantity, int Children);
    [GiveRecord("Packing.Shipment")] private sealed record Shipment(Rate[] Standard, Rate[] Offers, Line[] Lines);
    [GiveRecord("Packing.Quote")] private readonly record struct Quote(int Regular, int Special);

    private static void Packing()
    {
        var forest = Source("Forest");
        var names = Source("NameTable");
        var pack = Source("Packing");
        var trees = GiveModule.Create("Give.Forests", [forest]);
        var scopes = GiveModule.Create("Give.NameTables", [names]);
        var prices = GiveModule.CreateWithImports("Packing", [pack], [trees, scopes], new());
        var modules = GiveModule.ReadMany([Pin(trees), Pin(scopes)], new());
        var changed = GiveModule.Create("Give.Forests", [new(forest.Text + "\n", forest.Path)]);
        Reject<InvalidDataException>(() => GiveModule.ReadMany([Pin(prices), Pin(changed), Pin(scopes)], new()),
            "Stale pin");
        var direct = GivePackage.BindComponent<Shipment, Quote>("Packing.Price", [pack, forest, names]);
        var pinned = GivePackage.BindComponent<Shipment, Quote>("Packing.Price", [pack], modules);

        // Two identical cartons per shipment. Each carton contains three tins
        // and one padded sleeve with a bottle inside. The sleeve is on offer.
        var shipment = new Shipment([new("tin", 5), new("bottle", 20), new("sleeve", 3), new("carton", 10)],
            [new("sleeve", 0), new("bottle", 12)],
            [new("tin", 3, 0), new("bottle", 1, 0), new("sleeve", 1, 1), new("carton", 2, 2)]);
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            Quote Run(Shipment input) => strict ? component.RunChecked(input) : component.Run(input);
            void Invalid(Shipment input, ScalarFailure expected = ScalarFailure.Contract)
            {
                var result = component.TryRun(input, strict);
                Check(result is ScalarResult<Quote>.Failure error && error.Kind == expected,
                    $"Expected {expected}, got {result}");
            }

            Check(Run(shipment) == new Quote(96, 74), "Nested carton price");
            Check(Run(shipment with { Offers = [] }) == new Quote(96, 96), "Empty offer");
            foreach (int width in new[] { 1, 2, 7, 16, 33 })
            {
                var lines = Enumerable.Range(1, width).Select(i => new Line("tin", i, 0))
                    .Append(new Line("carton", 2, width)).ToArray();
                int quantity = width * (width + 1) / 2;
                var offer = shipment with { Offers = [new("tin", 4)], Lines = lines };
                Check(Run(offer) == new Quote(20 + quantity * 10, 20 + quantity * 8), "Wide carton");
            }
            Invalid(shipment with { Lines = [] });
            Invalid(shipment with { Lines = shipment.Lines[..^1] });
            Invalid(shipment with { Lines = [new("tin", 1, 1)] });
            Invalid(shipment with { Lines = [new("tin", 1, -1)] });
            Invalid(shipment with { Lines = [new("tin", 0, 0)] });
            Invalid(shipment with { Lines = [new("Tin", 1, 0)] });
            Invalid(shipment with { Offers = [new("tin", 3), new("tin", 1)] });
            Invalid(shipment with { Standard = [.. shipment.Standard, new("tin", 3)] });
            Invalid(shipment with { Offers = [new("bottle", -1)] });
            Invalid(shipment with { Lines = [new("tin", int.MaxValue, 0)] }, ScalarFailure.Overflow);
        }
    }
}
