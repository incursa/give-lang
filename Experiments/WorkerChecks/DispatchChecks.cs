// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    private const string Place = "Dispatch.Place";
    private static readonly HostBinding Supplier = new(new("host.Dispatch.Supplier", ["int"], "int", Effect.Read));
    private static readonly HostBinding Save = new(new("host.Dispatch.Save", ["int", "int", "int"], "int",
        Effect.Ordered, "ledger"), "ledger");

    private static LinkedEntry DispatchLink(EntryPackage package) => package.Link([Place], [Supplier, Save])[Place];

    private static async Task DispatchChecks(string[] args)
    {
        DispatchCase? custom = null;
        bool json = args is ["--json"];
        if (!json && args.Length != 0)
        {
            if (args is not [var a, var b, var n] || !int.TryParse(a, out int first) ||
                !int.TryParse(b, out int second) || !int.TryParse(n, out int workers) || workers is < 1 or > 3)
            {
                Console.Error.WriteLine("Usage: --dispatch [--json | FIRST SECOND WORKERS] (two int bins and 1..3 workers)");
                Environment.ExitCode = 2;
                return;
            }
            custom = new("custom", first, second, workers);
        }
        var ids = new SourceText(Source("indexed.Locations.gv").Text, "Locations.gv");
        var stock = new SourceText(Source("indexed.Stock.gv").Text, "Stock.gv");
        var length = Source("Length.gv");
        var frozen = Source("FrozenDictionary.gv");
        var file = Source("Dispatch.gv");
        var keys = GiveModule.Create("Locations", [ids]);
        var units = GiveModule.Create("Length", [length]);
        var maps = GiveModule.Create("FrozenCollections", [frozen]);
        var library = GiveModule.CreateWithImports("Stock", [stock], [keys, units, maps], new());
        var pins = GiveModule.ReadMany(new[] { library, keys, units, maps }.Select(m =>
        {
            var wire = m.Write();
            return ((ReadOnlyMemory<byte>)wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        }), new());
        EntryPackage Compile(string text, SourceText? packing = null)
        {
            var caller = new SourceText(text, file.Path);
            var sources = new List<SourceText> { caller, stock, ids, frozen, length };
            var imports = pins.ToList();
            if (packing != null)
            {
                sources.Add(packing);
                var wire = GiveModule.Create("Packing", [packing]).Write();
                imports.Add(GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire))));
            }
            var source = new GivePackage([.. sources], entries: [Place]);
            var pinned = new GivePackage([caller], modules: [.. imports], entries: [Place]);
            var bytes = pinned.Model.Write();
            Check(bytes.SequenceEqual(source.Model.Write()), "Source and sealed dispatch differ");
            return EntryPackage.Read(bytes);
        }
        var raw = Compile(file.Text);
        var entry = DispatchLink(raw);
        var domain = new EffectDomain();
        if (custom != null)
        {
            await DispatchRun(entry, domain, custom, false, false);
            return;
        }
        foreach (var grant in new HostBinding[][] { [], [Save], [Supplier],
            [Supplier, new(Save.Contract with { Resource = "another" }, "ledger")],
            [Supplier with { Contract = Supplier.Contract with { Effect = Effect.Pure } }, Save] })
        {
            try { raw.Link([Place], [.. grant]); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Missing dispatch authority");
        }

        var peer = new SourceText("namespace Dispatch; private int Identity(int x){return x;}", "Peer.gv");
        void Refuse(Action build, string code = "GV2130")
        {
            try { build(); }
            catch (InvalidDataException e) when (e.Message.Contains(code)) { return; }
            throw new Exception("Admitted an unsupported stored-owner application");
        }
        Refuse(() => new GivePackage([file], modules: pins));
        Refuse(() => new GivePackage([file, peer], modules: pins, entries: [Place]));
        foreach (string unsupported in new[]
        {
            file.Text.Replace("read int Supplier", "ordered ledger int Spare(int x); read int Supplier"),
            file.Text.Replace("ordered ledger int", "ordered ledger(stock) int")
        })
            Refuse(() => new GivePackage([new(unsupported, file.Path)], modules: pins, entries: [Place]));
        Refuse(() => GiveModule.CreateWithImports("Dispatch", [file], pins, new()), "GV4003");
        var reduced = DispatchLink(GiveSpecialization.Apply(raw));
        // Extract the same loop, leaving the original helper as the caller.
        int start = file.Text.IndexOf("private int Units", StringComparison.Ordinal);
        int end = file.Text.IndexOf("private int Quote", StringComparison.Ordinal);
        var packing = new SourceText("namespace Packing;\n" +
            file.Text[start..end].Replace("private int Units", "public int Scan"), "Packing.gv");
        var extracted = Compile(file.Text.Remove(start, end - start)
            .Insert(start, "private int Units(bytes tickets) { return Scan(tickets); }\n")
            .Replace("import Stock;", "import Stock; import Packing;"), packing);
        var wrapped = DispatchLink(extracted);
        var inline = DispatchLink(Compile(file.Text
            .Replace("Quote(first)", "WithDelivery(first, false, Supplier(first))")
            .Replace("Quote(second)", "WithDelivery(second, false, Supplier(second))")));
        var reversed = DispatchLink(Compile(file.Text.Replace("booked + confirmed", "confirmed + booked")));
        var serial = DispatchLink(Compile(file.Text.Replace("public int Place", "public serial int Place")));
        var named = DispatchLink(Compile(file.Text.Replace("var b = Quote(second);", "var b = a;")));
        foreach (bool reference in new[] { true, false })
        {
            int ordinaryVisits = await DispatchEdges(raw, entry, domain, reference);
            int wrappedVisits = await DispatchEdges(extracted, wrapped, domain, reference, "Packing.Scan");
            async Task Test(DispatchCase c, LinkedEntry? target = null)
                => await DispatchRun(target ?? entry, domain, c, reference, json,
                    target == wrapped ? wrappedVisits : c.Name is "held" or "inline" ? ordinaryVisits : null);
            foreach (int workers in new[] { 1, 2, 3 })
            {
                foreach (int capacity in new[] { 1, 2 })
                    await Test(new("held", Workers: workers, Capacity: capacity, ExpectedPending: capacity));
                await Test(new("inline", Workers: workers, ExpectedPending: 2), inline);
                await Test(new("wrapped", Workers: workers, ExpectedPending: 2), wrapped);
                await Test(new("wrapped-zero", 1, 7, workers, ExpectedPending: 0), wrapped);
                await Test(new("inline-zero", 1, 7, workers, ExpectedPending: 0), inline);
                await Test(new("zero", 1, 7, workers, ExpectedPending: 0));
                await Test(new("one", 1, 8, workers, ExpectedPending: 1));
                await Test(new("other", 8, 1, workers, ExpectedPending: 1));
                await Test(new("supplied-zero", 1, 8, workers));
                await Test(new("same-key", 2, 2, workers));
                await Test(new("named", 2, 2, workers), named);
                await Test(new("reads-fail", Workers: workers));
                await Test(new("reads-fail-forward", Workers: workers));
                await Test(new("cancel-read", Workers: workers, Capacity: 1));
                await Test(new("cancel-save", Workers: workers));
                await Test(new("cancel-unknown", Workers: workers));
                await Test(new("cancel-queued", 1, 7, workers));
                await Test(new("cancel-loop", Workers: workers));
            }
            await Test(new("specialized"), reduced);
            await Test(new("reversed"), reversed);
            await Test(new("serial"), serial);
            await Test(new("serial-invalid", 0, 8), serial);
            await Test(new("invalid", 0, 1000));
            await Test(new("last-fit", 6, 1, Edge: 7));
            await Test(new("overflow", 6, 1, Edge: 8));
            await Test(new("receipts"));
            await Test(new("forward"));
            await Test(new("save-fails"), reversed);
            await ConcurrentDispatch(entry, domain, reference);
            await DispatchOrdering(reference);
        }
        await CheckCompletionBoundaries();
        if (!json) Console.WriteLine("PASS dispatch");
    }

    private sealed record DispatchCase(string Name, int First = 2, int Second = 8, int Workers = 2,
        int Capacity = 2, int? ExpectedPending = null, byte? Edge = null)
    {
        public bool GateWorkers => ExpectedPending.HasValue;
        public object[] Args => Edge is byte last ? [First, Second, new byte[] { last }, Array.Empty<byte>(), Array.Empty<byte>()]
            : [First, Second, new byte[] { 3, 4, 255, 90 }, new byte[] { 6, 1, 2 }, new byte[] { 2, 0, 255, 100 }];
    }
}
