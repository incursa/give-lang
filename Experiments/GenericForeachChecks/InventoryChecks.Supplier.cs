// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private const string DeskEntry = "Desk.main";
    private const string Offer = "host.Desk.Supplier";
    private static readonly HostBinding SupplierGrant = new(new(Offer, ["int"], "int", Effect.Read));

    private async Task Supplier(bool typed)
    {
        var frozen = new SourceText(Read("FrozenDictionary.gv"), "FrozenDictionary.gv");
        var locations = new SourceText(Read(typed ? "indexed.Locations.gv" : "bins.Locations.gv"), "Locations.gv");
        var source = Caller(Read(typed ? "indexed.Stock.gv" : "frozen.Stock.gv"));
        var desk = new SourceText(Read("supply.Desk.gv"), "Desk.gv");
        var ids = Pin("Locations", locations);
        var units = Pin("Length", length);
        var maps = Pin("FrozenCollections", frozen);
        ImmutableArray<GiveModule> imports = [ids, units, maps];
        var library = GiveModule.CreateWithImports("Stock", [source], imports, new());
        Profile(library, Storage, ids, units, maps);
        var pins = Reopen(library.Write(), ids.Write(), maps.Write(), units.Write());

        SupplierScope(desk, source, locations, frozen, pins);
        await QuoteOrders(source, locations, frozen, pins);

        // The appended public operation changes the pin without altering
        // the other desk's reachable program.
        var prior = Caller(source.Text[..source.Text.IndexOf("\npublic int WithDelivery", StringComparison.Ordinal)]);
        var baseline = GiveModule.CreateWithImports("Stock", [prior], imports, new());
        var older = Reopen(baseline.Write(), maps.Write(), units.Write(), ids.Write());
        var client = new SourceText(Read("bins.Desk.gv"), "Desk.gv");
        var before = new GivePackage([client], modules: older, entries: [DeskEntry]).Model.Write();
        if (!typed)
            Check(Hash(baseline.Write()) == "f3a7d83e00fbce243c70f0bec97db7a09575f7bbaa7d2ad93a0d093a84a9f9f5" &&
                Hash(before) == "ede2ad3f58b224ba4c030978940b7384ee1f8e5e1de8dfcf30a5935dd8116488",
                "Earlier numeric rack or pin changed.");
        Check(before.SequenceEqual(new GivePackage([client], modules: pins, entries: [DeskEntry]).Model.Write()),
            "Earlier seven-bin desk or pin changed.");
        Reject(() => new GivePackage([desk], modules: older, entries: [DeskEntry]), "WithDelivery");

        GivePackage? warm = null;
        byte[]? first = null;
        foreach (bool arrived in new[] { false, true, false })
        {
            var file = new SourceText(desk.Text.Replace("= false;", arrived ? "= true;" : "= false;"), desk.Path);
            var editable = new GivePackage([source, file, locations, length, frozen], warm, entries: [DeskEntry]);
            var mixed = new GivePackage([file, source], editable, modules: imports, entries: [DeskEntry]);
            var package = new GivePackage([file], mixed, modules: pins, entries: [DeskEntry]);
            var wire = package.Model.Write();
            Check(package.Model.Version == "give.entries.v17" && editable.Model.Write().SequenceEqual(wire) &&
                mixed.Model.Write().SequenceEqual(wire), "Supplier binding depends on pin placement.");
            first ??= wire;
            Check(first.SequenceEqual(wire) != arrived, "Arrival flag was lost on edit or undo.");
            warm = package;
            var reloaded = EntryPackage.Read(wire);
            var specialized = GiveSpecialization.Apply(reloaded);
            foreach (var model in new[] { reloaded, specialized })
            {
                Reject(() => model.Link([DeskEntry], []), Offer);
                Reject(() => model.Link([DeskEntry], [new(new("host.Stock.Supplier", ["int"], "int", Effect.Read))]), Offer);
                Reject(() => model.Link([DeskEntry], [new(new(Offer, ["int"], "long", Effect.Read))]), Offer);
                var link = model.Link([DeskEntry], [SupplierGrant])[DeskEntry];
                await SupplyCases(link, arrived);
                await StopSupply(link);
            }
        }
    }

    private void SupplierScope(SourceText desk, SourceText stockFile, SourceText ids, SourceText frozen,
        ImmutableArray<GiveModule> pins)
    {
        const string branch = "North.Desk";
        const string entry = branch + ".main";
        var main = new SourceText(desk.Text.Replace("namespace Desk;", "namespace North.Desk;")
            .Replace("read int Supplier(int number);", ""), "Desk.gv");
        var peer = new SourceText("namespace North.Desk; read int Supplier(int number);" +
            "private int Marker(){return 1;}", "Supplier.gv");
        var source = new GivePackage([stockFile, ids, frozen, length, main, peer], entries: [entry]);
        var sealedApp = new GivePackage([main, peer], source, modules: pins);
        var wire = source.Model.Write();
        Check(wire.SequenceEqual(sealedApp.Model.Write()), "Dotted name or companion hook changed the package.");
        Reject(() => sealedApp.Model.Link([entry], [SupplierGrant]), "host.North.Desk.Supplier");
        var grant = new HostBinding(new("host.North.Desk.Supplier", ["int"], "int", Effect.Read));
        var link = sealedApp.Model.Link([entry], [grant])[entry];
        var runner = new EntryRunner(link, (_, args) => args is [2] ? 5 : throw new Exception("Unexpected read."));
        Check(runner.Run([2]).Equals(1270), "Dotted supplier lookup failed.");
        var automatic = new GivePackage([peer, main, stockFile, ids, frozen, length], source);
        Check(automatic.Model.Link([entry], [grant])[entry] != null, "Implicit entry missed the read owner.");

        var foreign = new SourceText("namespace North.DeskExtra; public int Run(int n){return n;}", "Other.gv");
        Reject(() => new GivePackage([foreign, peer, main], sealedApp, modules: pins,
            entries: ["North.DeskExtra.Run"]), "GV2130");
        Reject(() => new GivePackage([foreign, main, peer], modules: pins,
            entries: [entry, "North.DeskExtra.Run"]), "GV2130");
        Reject(() => new GivePackage([foreign, peer, main], sealedApp, modules: pins), "GV2130");
        var importing = new SourceText("namespace Outside; import North.Desk; public int Run(int n){return main(n);}",
            "Outside.gv");
        Reject(() => new GivePackage([importing, main, peer], sealedApp, modules: pins, entries: [entry]), "GV2130");
        var unrelated = new SourceText("namespace Extra; read int Rate(int n);public int Other(int n){return n;}",
            "Extra.gv");
        Reject(() => new GivePackage([main, peer, unrelated], sealedApp, modules: pins, entries: [entry]), "GV2130");
        Reject(() => new GivePackage([main, peer], modules: [.. pins, Pin("Extra", unrelated)], entries: [entry]),
            "GV2130");
        Reject(() => GiveModule.CreateWithImports(branch, [main, peer], pins, new()), "GV2130");
        Check(new GivePackage([peer, main], sealedApp, modules: pins, entries: [entry]).Model.Write().SequenceEqual(wire),
            "Reordering the hook declaration changed the result.");

        // Warm reuse of the storage file must not retain imported-element
        // permission if another physical file declares a hook in its unit.
        var storage = new GivePackage([stock, length, page], entries: [Entry]);
        var hook = new SourceText("namespace Stock; read int Cost(int n); private int Spare(){return 0;}", "Peer.gv");
        Reject(() => new GivePackage([hook, stock, page, length], storage, entries: [Entry]), "GV2084");
        Reject(() => new GivePackage([stock, hook], modules: [Pin("Give.Collections", page), Pin("Length", length)],
            entries: [Entry]), "GV2084");
        Check(new GivePackage([stock, length, page], storage, entries: [Entry]).Model.Write()
            .SequenceEqual(storage.Model.Write()), "Failed sibling edit changed the old snapshot.");

        // Automatic entry selection also includes editable library exports.
        // They cannot turn an otherwise private reader into an application.
        var hidden = new SourceText(main.Text.Replace("public int main", "private int main"), main.Path);
        Reject(() => new GivePackage([hidden, peer, stockFile, ids, frozen, length], automatic), "GV2130");
    }

    private async Task SupplyCases(LinkedEntry link, bool arrived)
    {
        (int number, int? reply, object expected)[] cases = [
            (1, null, 0), (2, arrived ? null : 5, arrived ? 0 : 1270), (12, null, "Overflow"),
            (0, null, "Contract"), (4, -1, "Contract"), (6, null, 2147483640), (8, 0, 0),
            (999, 8454661, "Overflow"), (1000, null, "Contract"), (7, null, 3302), (-1, null, "Contract"),
            (2, arrived ? null : 5, arrived ? 0 : 1270)
        ];
        foreach (bool strict in new[] { true, false })
        foreach (var (number, reply, expected) in cases)
        {
            int calls = 0;
            object Respond(HostBinding host, object[] args)
            {
                Check(++calls == 1 && reply != null && host.Contract.Name == Offer &&
                    args is [int requested] && requested == number, "Unexpected supplier call for " + number);
                return reply!.Value;
            }
            foreach (string mode in new[] { "sync", "ready", "held" })
            {
                calls = 0;
                object result;
                try
                {
                    if (mode == "sync")
                    {
                        var runner = new EntryRunner(link, Respond);
                        result = strict ? runner.RunChecked([number]) : runner.Run([number]);
                    }
                    else
                    {
                        var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                        var runner = new AsyncEntryRunner(link, (host, args, _) =>
                        {
                            var value = Respond(host, args);
                            return mode == "held" ? gate.Task : Task.FromResult(value);
                        });
                        var run = strict ? runner.RunCheckedAsync([number]) : runner.RunAsync([number]);
                        if (mode == "held" && reply != null)
                        {
                            Check(calls == 1 && !run.IsCompleted, "Lookup did not wait for the supplier.");
                            gate.SetResult(reply.Value);
                        }
                        result = await run.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { result = failure.ToString(); }
                Check(expected.Equals(result) && calls == (reply == null ? 0 : 1),
                    $"Supplier {mode}, checked {strict}, bin {number}, expected {expected}, got {result}, {calls} reads");
                outcomes++;
            }
        }
    }

    private async Task StopSupply(LinkedEntry link)
    {
        foreach (bool strict in new[] { true, false })
        {
            int calls = 0;
            var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new AsyncEntryRunner(link, async (host, args, token) =>
            {
                Check(host.Contract.Name == Offer && args is [4], "Wrong held supplier request.");
                using var registration = token.Register(() => observed.TrySetResult());
                return ++calls <= 2 ? await gate.Task : 5;
            });
            Task<object> Ask(CancellationToken stop = default) =>
                strict ? runner.RunCheckedAsync([4], stop) : runner.RunAsync([4], stop);

            using var cancel = new CancellationTokenSource();
            var run = Ask(cancel.Token);
            Check(calls == 1 && !run.IsCompleted, "Expected a held supplier.");
            cancel.Cancel();
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(!run.IsCompleted, "Canceled lookup returned before cleanup.");
            gate.SetResult(5);
            try { await run; throw new Exception("Canceled lookup returned a result."); }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token) { checks++; }

            gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var error = new IOException("supplier unavailable");
            var failed = Ask();
            Check(calls == 2 && !failed.IsCompleted, "Expected the second request to wait for its own reply.");
            gate.SetException(error);
            try { await failed; throw new Exception("Provider failure became a Give value."); }
            catch (IOException e) when (ReferenceEquals(e, error)) { checks++; }
            Check((await Ask()).Equals(1270) && calls == 3, "Provider failure leaked into the next request.");
        }
    }
}
