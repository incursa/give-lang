// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

internal static class TypedParcels
{
    private static SourceText Read(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "parcels", name + ".gv")), name + ".gv");

    private static PublishedRecord Record(string name, params (string Name, object Value)[] data) =>
        new("Loads." + name, data.ToDictionary(f => f.Name, f => f.Value));
    private static PublishedCase Case(string name, params (string Name, object Value)[] data) =>
        new("Loads.Consignment", name, data.ToDictionary(f => f.Name, f => f.Value));
    private static PublishedRecord Parcel(int n) => Record("Parcel", ("units",n));
    private static PublishedRecord Route(params PublishedCase[] items) => Record("Route", ("stops",items));
    private static PublishedCase Pick(params PublishedRecord[] items) => Case("PickUp", ("goods",items));
    private static PublishedCase Drop(int fee, params PublishedRecord[] items) =>
        Case("Drop", ("delivery", Record("Stop", ("freight",items), ("fee",fee))));
    private static PublishedCase Adjust(params int[] items) => Case("Adjust", ("entries",items));

    public static void Run()
    {
        int checks = 0;
        void Check(bool yes, string reason)
        {
            if (!yes) throw new Exception("Collection payload: " + reason);
            checks++;
        }
        void Throws<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T) { checks++; return; }
            throw new Exception("Missing " + typeof(T).Name);
        }

        var loads = Read("Loads");
        var prices = Read("Price");
        var pin = GiveModule.Create("Loads", [loads]);
        var make = GivePackage.BindDataComponent("Loads.Build", loads);
        var price = GivePackage.BindDataComponent("Price.Cost", prices, modules: [pin]);
        var copy = GivePackage.BindDataComponent("Transit.Pass", new("""
            namespace Transit;
            import Loads;
            public Route Pass(Route input) { return input; }
            """, "Transit.gv"), modules: [pin]);
        var operation = price.Input.Fields.Single().Type.Element!;
        Check(operation.Cases[1].Fields.Single().Type.Element!.Name == "Loads.Parcel"
            && operation.Cases[2].Fields.Single().Type.Name == "Loads.Stop" &&
            operation.Cases[3].Fields.Single().Type.Name == "int[]", "nested public types");

        foreach (var reference in new[] { false, true })
        {
            void Total(object input, int expected, int visits)
            {
                int spent = 0;
                var answer = price.TryRun(input, reference, iterations: new(visits, e =>
                {
                    if (e.Phase == IterationPhase.Visit) spent++;
                }));
                Check(answer is ScalarResult<object>.Success ok && ok.Value.Equals(expected)
                    && spent == visits, $"expected {expected} in {visits} visits");
                if (visits > 0) Throws<IterationLimitException>(() =>
                    price.TryRun(input, reference, iterations: new(visits-1)));
            }
            void Failure(PublishedRecord input, ScalarFailure reason) =>
                Check(price.TryRun(input, reference) is ScalarResult<object>.Failure bad &&
                    bad.Kind == reason, reason.ToString());
            var original = reference ? make.RunChecked(12) : make.RunPrepared(12);
            Total(original, 54, 7);
            Total(Route(), 0, 0);
            Total(Route(Case("Closed"), Pick(), Drop(9)), 9, 3);
            Total(Route(Adjust(20,40), Pick(Parcel(3)), Drop(1, Parcel(5))), 32, 5);
            Throws<EntryCallLimitException>(() => copy.TryRun(original, reference, callLimit: 2));
            var detached = ((ScalarResult<object>.Success)copy.TryRun(original, reference, callLimit: 3)).Value;
            var stops = (PublishedCase[])((PublishedRecord)original).Fields["stops"];
            ((PublishedRecord[])stops[0].Fields["goods"])[0] = Parcel(15);
            ((int[])stops[2].Fields["entries"])[0] = 9;
            Total(original, 66, 7);
            Total(detached, 54, 7);
            Total(make.Run(12), 54, 7);
            Failure(Route(Pick(Parcel(0))), ScalarFailure.Contract);
            Failure(Route(Drop(7, Parcel(9), Parcel(-1))), ScalarFailure.Contract);
            Failure(Route(Adjust()), ScalarFailure.Bounds);
            Failure(Route(Pick(Parcel(int.MaxValue))), ScalarFailure.Overflow);
            // A component validates every selected host field before invoking
            // the consumer, including a later value the consumer might skip.
            Failure(Route(Adjust(), Drop(1, Parcel(0))), ScalarFailure.Contract);
            Throws<InvalidDataException>(() => price.Run(Route(Pick(Parcel(1) with { Type = "Other.Parcel" }))));
            Throws<InvalidDataException>(() => price.Run(Route(Case("PickUp", ("goods",new int[]{1})))));
            Throws<InvalidDataException>(() => price.Run(Route(Case("Closed", ("entries", Array.Empty<int>())))));
            var closed = Route([.. Enumerable.Repeat(Case("Closed"), 257)]);
            Check(copy.TryRun(closed, reference, callLimit: 0) is ScalarResult<object>.Success, "no inactive checks");
            Total(closed, 0, 257);
            // Direct payload collections and records containing collections
            // use different offsets in the same immutable outer array.
            foreach (var count in new[] { 1, 31, 32, 33, 64, 65, 256 })
            {
                var row = Enumerable.Range(1, count).Select(Parcel).ToArray();
                int sum = count * (count + 1) / 2;
                Total(Route(Pick(row), Drop(2,row), Pick(), Adjust(-2)), 3 * sum, 4 + count * 2);
            }
        }
        Console.WriteLine($"PASS {checks} variable collection payload, demand, quota and snapshot checks");
    }
}
