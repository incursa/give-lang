// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    [GiveRecord("Receiving.Arrival")]
    private readonly record struct Arrival(string Dock, ulong Tag);
    [GiveRecord("Receiving.Shipment")]
    private sealed record Shipment(string Dock, ulong[] Tags);

    private static void CheckShipments(SourceText index, GiveModule library)
    {
        var receiving = Load("Receiving.gv");
        var caller = Load("Gate.gv");
        var bytes = GiveModule.CreateWithImports("Receiving", [receiving], [library], new()).Write();
        var raw = JsonElement.Parse(bytes);
        Check(raw.GetProperty("schema").GetString() == "give.module.v49" &&
              raw.GetProperty("profile").GetString() == "give.module.v48" &&
              raw.GetProperty("features").EnumerateArray().Select(x => x.GetString())
                 .SequenceEqual(["privateCollections"]), "Private collection feature");
        var dependency = library.Write();
        var modules = GiveModule.ReadMany([(bytes, Pin(bytes)), (dependency, Pin(dependency))], new());
        Check(modules[0].Write().SequenceEqual(bytes), "Private collection pin changed on load");
        var changed = GiveModule.Create("Indexes", [new(index.Text + "\n", index.Path)]).Write();
        Throws<InvalidDataException>(() => GiveModule.ReadMany([(bytes, Pin(bytes)), (changed, Pin(changed))], new()));
        foreach (var bad in new[]
        {
            Edit(bytes, doc => doc["features"]![0] = "collectionKeys"),
            Edit(bytes, doc => { doc["schema"] = "give.module.v48"; doc.AsObject().Remove("features");
                                 doc.AsObject().Remove("profile"); }),
            Edit(bytes, doc => doc["features"]![0] = "fixedWords")
        })
            Throws<InvalidDataException>(() =>
                GiveModule.ReadMany([(bad, Pin(bad)), (dependency, Pin(dependency))], new()));
        var fake = Edit(dependency, doc => doc["features"]!.AsArray().Add("privateCollections"));
        Throws<InvalidDataException>(() => GiveModule.Read(fake, Pin(fake)), "GV2133");

        const string pack = "Receiving.GroupByDock", read = "Gate.LastRepeat";
        var direct = GivePackage.BindComponent<Arrival[], Shipment[]>(pack, [receiving, index]);
        var sealedIndex = GivePackage.BindComponent<Arrival[], Shipment[]>(pack, [receiving], [library]);
        var imported = GivePackage.BindComponent<Arrival[], PublishedCase>(read, [caller], modules);
        var all = GivePackage.BindComponent<Arrival[], PublishedCase>(read, [caller, receiving, index]);
        string[] keys = ["Aa", "BB", "aa", "part", "PART", "", "y", "𐐷", "A", "B", "C", "D", "E", "F", "G", "H", "I"];
        ulong[] tags = [0, 1, ulong.MaxValue, 1UL<<53, (1UL<<53)+1, 1UL<<63];
        foreach (var n in new[] { 0, 1, 2, 7, 8, 12, 15, 16, 17, 37, 65, 129 })
        foreach (var width in new[] { 1, 2, 7, 17 })
        {
            var a = Enumerable.Range(0,n).Select(i => new Arrival(keys[(i * 13) % width],
                i < tags.Length ? tags[i] : (ulong)i)).ToArray();
            var original = a.ToArray();
            var groups = a.GroupBy(row => row.Dock, StringComparer.Ordinal)
                .Select(g => new Shipment(g.Key, g.Select(r => r.Tag).ToArray())).ToArray();
            var expected = groups.FirstOrDefault(g => g.Tags.Length > 1);
            foreach (var collect in new[] { direct, sealedIndex })
            foreach (bool fullyChecked in new[] { true, false })
            {
                var deliveries = fullyChecked ? collect.RunChecked(a) : collect.Run(a);
                Check(deliveries.Length == groups.Length &&
                      deliveries.Zip(groups).All(p => p.First.Dock == p.Second.Dock &&
                          p.First.Tags.AsSpan().SequenceEqual(p.Second.Tags)), $"Wrong shipment groups at {n}/{width}");
                if (a.Length > 0) deliveries[0].Tags[0] = ulong.MaxValue;
                Check(a.SequenceEqual(original), "Mutating a result changed a caller input");
            }
            foreach (var find in new[] { all, imported })
            foreach (var answer in new[] { find.Run(a), find.RunChecked(a) })
            {
                bool same = expected is null
                    ? answer.Case == "NoRepeat" && answer.Fields.Count == 0
                    : answer.Case == "Repeat" && answer.Fields.Count == 2 &&
                        answer.Fields["dock"].Equals(expected.Dock) && answer.Fields["tag"].Equals(expected.Tags[^1]);
                Check(answer.Type == "Gate.Review" && same,
                    $"Reopened groups gave the wrong repeated dock at {n}/{width}");
            }
        }

        // The consuming namespace can see a public Shipment and its tags,
        // never the private Load representation or the template's storage.
        Throws<InvalidDataException>(() => GivePackage.BindComponent<Arrival[], PublishedCase>(read,
            [new(caller.Text.Replace("return Review.NoRepeat();",
                "return Review.Repeat(\"x\",Load(ulong[]()).tags[0]);"), caller.Path)], modules), "MS5106");
    }
}
