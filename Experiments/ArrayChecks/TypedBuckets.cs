// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TypedBuckets
{
    [GiveRecord("Sorter.Ticket")]
    private sealed record Ticket(int Station, ulong Id, string[] Notes);
    [GiveRecord("Sorter.Queue")]
    private sealed record Queue(int Station, Ticket[] Jobs);

    private static SourceText Load(string file) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "buckets", file + ".gv")), file + ".gv");

    private static (ReadOnlyMemory<byte>, string) Pin(GiveModule module)
    {
        var image = module.Write();
        return (image, Convert.ToHexStringLower(SHA256.HashData(image)));
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool value, string reason)
        {
            if (!value) throw new Exception(reason);
            checks++;
        }
        void Refuse<T>(Action action) where T:Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name}.");
        }

        var buckets = Load("Buckets");
        var sorter = Load("Sorter");
        var desk = Load("Dispatch");
        var template = GiveModule.Create("Give.Buckets", [buckets]);
        var library = GiveModule.CreateWithImports("Sorter", [sorter], [template], new());
        var pins = GiveModule.ReadMany([Pin(library), Pin(template)], new());
        var edited = GiveModule.Create("Give.Buckets", [new(buckets.Text + "\n", buckets.Path)]);
        Refuse<InvalidDataException>(() => GiveModule.ReadMany([Pin(library),Pin(edited)], new()));
        var direct = GivePackage.BindComponent<Ticket[], Queue[]>("Sorter.Route", [sorter, buckets]);
        var mirror = new SourceText("namespace Mirror; import Sorter;" +
            "public Queue[] Copy(Ticket[] xs){return Route(xs);}", "Mirror.gv");
        // Ordinary package emission still requires a service entry.
        // Navigation accepts checked component-only sources in either order.
        Refuse<InvalidDataException>(() => new GivePackage([sorter, buckets]));
        var inspection = GivePackage.BindEditableLibraries([buckets, sorter]);
        Check(!inspection.HasEntries && inspection.VisibleFrom(sorter.Path).Any(d => d.Source.Path == buckets.Path),
            "Missing bucket definitions in the source-only library");
        Refuse<InvalidDataException>(() => _ = inspection.Model);
        Refuse<InvalidDataException>(() => new GivePackage([sorter, buckets], previous: inspection));
        var child = GivePackage.BindEditableLibraries([mirror, sorter, buckets], inspection);
        Check(!child.HasEntries && child.VisibleFrom(mirror.Path).Any(d => d.Source.Path == sorter.Path),
            "Expected direct imports of a component-only library");
        Refuse<InvalidDataException>(() => _ = child.Model);
        var brokenSorter = new SourceText(sorter.Text.Replace("AddItem(", "Missing("), sorter.Path);
        Refuse<InvalidDataException>(() => GivePackage.BindEditableLibraries([brokenSorter,buckets], inspection));
        var repaired = GivePackage.BindEditableLibraries([sorter,buckets], inspection);
        Check(!repaired.HasEntries, "Repaired snapshot unexpectedly exposed a service");
        Check(GivePackage.BindEditableLibraries([desk,sorter,buckets], repaired).HasEntries,
            "An ordinary entry should remain executable");
        var clients = new[] { direct,
            GivePackage.BindComponent<Ticket[], Queue[]>("Sorter.Route", [sorter], [template]),
            GivePackage.BindComponent<Ticket[], Queue[]>("Mirror.Copy", [mirror], pins) };
        foreach (var client in clients)
        foreach (bool reference in new[] {false, true})
        {
            Queue[] Route(Ticket[] input) => reference ? client.RunChecked(input) : client.Run(input);
            foreach (int size in new[] { 0, 1, 3, 6, 31, 129 })
            {
                var tickets = Enumerable.Range(0, size).Select(i => new Ticket((i * i + 2) % 3,
                    ulong.MaxValue - (ulong)i, Enumerable.Range(0, i % 4).Select(j => $"{i} / {j} 📐").ToArray())).ToArray();
                var result = Route(tickets);
                Check(result.Length == 3, "Missing queues");
                for (int i = 0; i < 3; ++i)
                {
                    var expected = tickets.Where(t => t.Station == i).ToArray();
                    var actual = result[i].Jobs;
                    Check(result[i].Station == i && actual.Length == expected.Length, "Wrong queue");
                    for (int j = 0; j < actual.Length; ++j)
                        Check(actual[j].Id == expected[j].Id && actual[j].Station == i &&
                            actual[j].Notes.SequenceEqual(expected[j].Notes), "Reordered or lost a field");
                }
            }
            string[] notes = ["original"];
            Ticket[] repeated = [new(1, 0, notes), new(1,0,notes)];
            var answer = Route(repeated);
            answer[1].Jobs[0].Notes[0] = "changed";
            Check(notes[0] == "original" && answer[1].Jobs[1].Notes[0] == "original" &&
                Route(repeated)[1].Jobs[0].Notes[0] == "original", "Leaked mutable child array");
            foreach (int invalid in new[] { -1, 3, int.MaxValue })
                Check(client.TryRun([..repeated, new(invalid, 1, [])], reference)
                    is ScalarResult<Queue[]>.Failure { Kind: ScalarFailure.Bounds }, "Invalid station");
            Refuse<IterationLimitException>(() => client.TryRun(repeated, reference, iterations: new(4)));
            Check(client.TryRun(repeated, reference, iterations: new(5))
                is ScalarResult<Queue[]>.Success { Value.Length: 3 }, "Unexpected visits after refusal");
        }

        string[] main = ["Dispatch.main"];
        var source = new GivePackage([buckets, sorter, desk], entries: [..main]);
        var pinned = new GivePackage([desk], modules: pins, entries: [..main]);
        Check(pinned.Model.Write().SequenceEqual(source.Model.Write()), "Changed package on reopening");
        await BatchRecords.VerifyCases(pinned.Model, main, Check, (0,-1,"Bounds"),(0,0,1),(0,1,0),(0,2,2),(0,3,"Bounds"));
        Console.WriteLine($"PASS {checks} nested bucket and queue checks");
    }
}
