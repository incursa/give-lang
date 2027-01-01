// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A read-bearing module is a source-backed contract. The saved body never
// grants host authority; the consuming application must bind that authority.
internal static class ReadModuleChecks
{
    private const string CarrierCode = """
        namespace Carrier;
        read int Rate(int zone);
        private int Hidden(int zone) { return Rate(zone); }
        public int Quote(int zone) requires (zone > 0) {
            return if (zone == 1) { 0 } else { Hidden(zone) };
        }
        """;
    private const string ClientCode = "namespace Client;import Carrier;public int main(int zone){return Quote(zone);}";
    private static readonly HostBinding Rate = new(new("host.Carrier.Rate", ["int"], "int", Effect.Read));

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Read module: " + reason);
    }

    private static string Pin(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static void Reject(Action action, string reason, string? message = null)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            Check(message == null || error.Message.Contains(message, StringComparison.Ordinal),
                reason + " failed for a different reason: " + error.Message);
            return;
        }
        throw new Exception("Read module accepted " + reason);
    }

    private static SourceText Carrier(string code = CarrierCode) => new(code, "Carrier.gv");
    private static SourceText Client(string code = ClientCode) => new(code, "Client.gv");
    private static GiveModule Seal(SourceText source)
    {
        byte[] data = GiveModule.Create("Carrier", [source]).Write();
        Check(Schema(data) == "give.module.v35", "standalone read version");
        using var json = JsonDocument.Parse(data);
        var reads = json.RootElement.GetProperty("reads");
        Check(reads.ValueKind == JsonValueKind.Array && reads.GetArrayLength() == 1,
            "missing or extra read contract");
        var read = reads[0];
        Check(read.GetProperty("name").GetString() == "host.Carrier.Rate" &&
            read.GetProperty("inputs").EnumerateArray().Single().GetString() == "int" &&
            read.GetProperty("output").GetString() == "int" &&
            read.GetProperty("effect").GetString() == "read", "read signature metadata");
        var restored = GiveModule.Read(data, Pin(data));
        Check(data.SequenceEqual(restored.Write()), "read module round trip");
        return restored;
    }

    private static string Schema(byte[] data) => JsonDocument.Parse(data).RootElement.GetProperty("schema").GetString()!;

    public static void Run()
    {
        Standalone();
        Dependency();
        Refusals();
        AliasAndEdits();
        Legacy();
        Console.WriteLine("PASS pinned read modules, transitive closure, authority, mutation and legacy checks");
    }

    private static void Standalone()
    {
        SourceText carrier = Carrier(), client = Client();
        var pinned = Seal(carrier);
        byte[] original = new GivePackage([carrier, client], entries: ["Client.main"]).Model.Write();
        byte[] replay = new GivePackage([client], modules: [pinned], entries: ["Client.main"]).Model.Write();
        Check(original.SequenceEqual(replay), "source/pin package parity");
        var package = EntryPackage.Read(replay);
        Reject(() => package.Link(["Client.main"], []), "missing grant", "host.Carrier.Rate");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Carrier.Rate", ["int"], "long", Effect.Read))]), "wrong result grant");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Client.Rate", ["int"], "int", Effect.Read))]), "wrong namespace grant");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Carrier.Rate", ["int"], "int", Effect.Pure))]), "wrong effect grant");
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var runner = new EntryRunner(package.Link(["Client.main"], [Rate])["Client.main"],
                (binding, args) => {
                    Check(binding.Contract.Name == Rate.Contract.Name && (int)args[0] == 2, "host identity");
                    calls++;
                    return 12;
                });
            object Run(int zone) => checkedRun ? runner.RunChecked([zone]) : runner.Run([zone]);
            Check(Run(1).Equals(0) && calls == 0, "skipped read");
            Check(Run(2).Equals(12) && calls == 1, "conditional read");
            try { _ = Run(0); throw new Exception("lost input contract"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
            Check(calls == 1, "invalid precondition entered provider");
        }
        var route = package.Link(["Client.main"], [Rate])["Client.main"];
        var pending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int asyncCalls = 0;
        var asynchronous = new AsyncEntryRunner(route, (_, _, _) => { asyncCalls++; return pending.Task; });
        Task<object> active = asynchronous.RunCheckedAsync([2]);
        Check(asyncCalls == 1 && !active.IsCompleted, "pinned held read admission");
        pending.SetResult(17);
        Check(active.GetAwaiter().GetResult().Equals(17) && asyncCalls == 1,
            "pinned held read settlement");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { _ = asynchronous.RunAsync([2], canceled.Token).GetAwaiter().GetResult();
            throw new Exception("accepted pre-canceled pinned read"); }
        catch (OperationCanceledException) { }
        Check(asyncCalls == 1, "pre-canceled pin admitted provider");
        Reject(() => new GivePackage([Client(
            "namespace Client;import Carrier;public int main(int zone){return Hidden(zone);}")],
            modules: [pinned], entries: ["Client.main"]), "private helper visible to consumer");
        byte[] moduleBytes = pinned.Write();
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(client), [pinned]), "scalar read link", "GV2129");
        Reject(() => GiveModule.ReadMany(GiveTextMode.LegacyExpansion,
            [(moduleBytes, Pin(moduleBytes))], new()), "legacy read module", "GV2129");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [client],
            modules: [pinned], entries: ["Client.main"]), "legacy read package", "GV2129");
        Mutations(moduleBytes);
    }

    private static void Dependency()
    {
        SourceText tariff = new("namespace Tariff;public int Adjust(int value){return value+1;}", "Tariff.gv");
        byte[] tariffBytes = GiveModule.Create("Tariff", [tariff]).Write();
        var tariffPin = GiveModule.Read(tariffBytes, Pin(tariffBytes));
        SourceText carrier = Carrier("""
            namespace Carrier;
            import Tariff;
            read int Rate(int zone);
            public int Quote(int zone) { return if(zone==1){0}else{Adjust(Rate(zone))}; }
            """);
        byte[] carrierBytes = GiveModule.CreateWithImports("Carrier", [carrier], [tariffPin], new()).Write();
        Check(Schema(carrierBytes) == "give.module.v36", "read with dependency version");
        var pins = GiveModule.ReadMany([(carrierBytes, Pin(carrierBytes)), (tariffBytes, Pin(tariffBytes))], new());
        Check(carrierBytes.SequenceEqual(pins[0].Write()), "read dependency round trip");
        SourceText client = Client();
        byte[] source = new GivePackage([tariff, carrier, client], entries: ["Client.main"]).Model.Write();
        byte[] pinned = new GivePackage([client], modules: pins, entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(pinned), "read dependency source/pin parity");
        var runner = new EntryRunner(EntryPackage.Read(pinned).Link(["Client.main"], [Rate])["Client.main"],
            (_, args) => (int)args[0] + 10);
        Check(runner.RunChecked([1]).Equals(0) && runner.Run([2]).Equals(13), "read dependency result");
        Reject(() => GiveModule.ReadMany([(carrierBytes, Pin(carrierBytes))], new()), "missing dependency");
        byte[] changedTariff = GiveModule.Create("Tariff", [new SourceText(
            "namespace Tariff;public int Adjust(int value){return value+2;}", "Tariff.gv")]).Write();
        Reject(() => GiveModule.ReadMany([(carrierBytes, Pin(carrierBytes)),
            (changedTariff, Pin(changedTariff))], new()), "stale dependency pin");
        Mutate(carrierBytes, doc => doc["schema"] = "give.module.v22", "read dependency relabel");
        var relabeled = JsonNode.Parse(carrierBytes)!;
        relabeled["schema"] = "give.module.v22";
        byte[] oldTag = JsonSerializer.SerializeToUtf8Bytes(relabeled);
        Reject(() => GiveModule.ReadMany([(oldTag, Pin(oldTag)),
            (tariffBytes, Pin(tariffBytes))], new()), "dependent old tag with valid closure", "GV2129");

        // A pure wrapper still needs the read profile when its sealed closure
        // can issue a read. The original Carrier grant remains the only one.
        SourceText broker = new("namespace Broker;import Carrier;public int Price(int zone){return Quote(zone);}", "Broker.gv");
        byte[] brokerBytes = GiveModule.CreateWithImports("Broker", [broker], pins, new()).Write();
        Check(Schema(brokerBytes) == "give.module.v36", "transitive read version");
        var closed = GiveModule.ReadMany([(brokerBytes, Pin(brokerBytes)),
            (carrierBytes, Pin(carrierBytes)), (tariffBytes, Pin(tariffBytes))], new());
        SourceText buyer = new("namespace Buyer;import Broker;public int main(int zone){return Price(zone);}", "Buyer.gv");
        byte[] direct = new GivePackage([tariff, carrier, broker, buyer], entries: ["Buyer.main"]).Model.Write();
        byte[] imported = new GivePackage([buyer], modules: closed, entries: ["Buyer.main"]).Model.Write();
        Check(direct.SequenceEqual(imported), "transitive source/pin parity");
        Reject(() => EntryPackage.Read(imported).Link(["Buyer.main"], []), "transitive missing grant");
    }

    private static void Mutations(byte[] data)
    {
        Reject(() => GiveModule.Read(data, new string('0', 64)), "stale module pin");
        Mutate(data, doc => doc["schema"] = "give.module.v33", "old module relabel", "GV2129");
        Mutate(data, doc => doc["reads"]!.AsArray()[0]!["name"] = "host.Other.Rate", "forged read name");
        Mutate(data, doc => doc["reads"]!.AsArray()[0]!["effect"] = "pure", "forged read effect");
        Mutate(data, doc => doc["reads"]!.AsArray()[0]!["inputs"] = new JsonArray("text"), "forged read input");
        Mutate(data, doc => doc.AsObject().Remove("reads"), "removed read surface");
    }

    private static void Mutate(byte[] data, Action<JsonNode> edit, string reason, string? message = null)
    {
        var document = JsonNode.Parse(data)!;
        edit(document);
        byte[] changed = JsonSerializer.SerializeToUtf8Bytes(document);
        Reject(() => GiveModule.Read(changed, Pin(changed)), reason, message);
    }

    private static void Refusals()
    {
        Reject(() => GiveModule.Create("Carrier", [Carrier(
            "namespace Carrier;ordered ledger int Save(int n);public int Quote(int n){return Save(n);}")]),
            "ordered module");
        Reject(() => GiveModule.Create("Carrier", [Carrier(
            "namespace Carrier;read int Rate(int n);private const int X=Rate(1);public int Quote(){return X;}")]),
            "build-time read");
        Reject(() => GiveModule.Create("Carrier", [Carrier(
            "namespace Carrier;read int Rate(int n);private int Bad(){return Missing();}" +
            "public int Quote(int n){return Rate(n);}")]), "dormant invalid body");
        Reject(() => GiveModule.Create("Carrier", [Carrier(
            "namespace Carrier;read int Rate(int n);ordered ledger int Save(int n);" +
            "public int Quote(int n){return Save(Rate(n));}")]), "mixed read and ordered module");
        SourceText flat = new("read int Rate();int main(){return Rate();}", "Flat.gv");
        Reject(() => GiveModule.Create("Carrier", SyntaxTree.ParseGiveText(flat)), "legacy flat read module");
    }

    private static void AliasAndEdits()
    {
        SourceText library = Carrier("""
            namespace Carrier;
            read string Rate(string key);
            public string Quote(string key) { return Rate(key); }
            """);
        SourceText client = Client("""
            namespace Client;
            import Carrier;
            private record string { int local; }
            public text main(text key) { return Quote(key); }
            """);
        byte[] bytes = GiveModule.Create("Carrier", [library]).Write();
        using (var json = JsonDocument.Parse(bytes))
        {
            var read = json.RootElement.GetProperty("reads")[0];
            Check(read.GetProperty("inputs")[0].GetString() == "text" &&
                read.GetProperty("output").GetString() == "text", "declaring string alias");
        }
        var pin = GiveModule.Read(bytes, Pin(bytes));
        byte[] direct = new GivePackage([library, client], entries: ["Client.main"]).Model.Write();
        byte[] linked = new GivePackage([client], modules: [pin], entries: ["Client.main"]).Model.Write();
        Check(direct.SequenceEqual(linked), "client string record captured library alias");
        var grant = new HostBinding(new("host.Carrier.Rate", ["text"], "text", Effect.Read));
        var run = new EntryRunner(EntryPackage.Read(linked).Link(["Client.main"], [grant])["Client.main"],
            (_, args) => (string)args[0] + "!");
        Check(run.RunChecked(["abc"]).Equals("abc!") && run.Run(["xyz"]).Equals("xyz!"),
            "declaring string alias at runtime");
        Reject(() => GiveModule.Create("Carrier", [Carrier("""
            namespace Carrier;
            public record string { int value; }
            read string Rate(string key);
            public string Quote(string key) { return Rate(key); }
            """)]), "local string nominal as a read port");

        SourceText first = Carrier();
        SourceText buyer = Client();
        var firstPackage = new GivePackage([first, buyer], entries: ["Client.main"]);
        SourceText changed = Carrier(CarrierCode.Replace("Hidden(zone) }", "Hidden(zone) + 1 }",
            StringComparison.Ordinal));
        Check(changed.Text != first.Text, "body edit fixture did not change");
        var warm = new GivePackage([changed, buyer], previous: firstPackage, entries: ["Client.main"]);
        var cold = new GivePackage([changed, buyer], entries: ["Client.main"]);
        byte[] changedPinBytes = GiveModule.Create("Carrier", [changed]).Write();
        var changedPin = GiveModule.Read(changedPinBytes, Pin(changedPinBytes));
        byte[] imported = new GivePackage([buyer], modules: [changedPin], entries: ["Client.main"]).Model.Write();
        Check(warm.Model.Write().SequenceEqual(cold.Model.Write()) &&
            imported.SequenceEqual(cold.Model.Write()) &&
            !firstPackage.Model.Write().SequenceEqual(cold.Model.Write()), "warm/cold/stale body identity");
        int Value(byte[] data) => (int)new EntryRunner(EntryPackage.Read(data).Link(["Client.main"], [Rate])["Client.main"],
            (_, _) => 12).Run([2]);
        Check(Value(firstPackage.Model.Write()) == 12 && Value(imported) == 13,
            "old and edited read helper results");
    }

    private static void Legacy()
    {
        SourceText pure = new("namespace Legacy;public int main(int n){return n+2;}", "Legacy.gv");
        byte[] bytes = new GivePackage([pure]).Model.Write();
        Check(Pin(bytes) == "c7f6f51081bc554295fd9d04a350412b40d1ed41c0effb8f2345122a45d252f7",
            "old pure package changed");
        SourceText pureLibrary = new("namespace Legacy;public int Add(int n){return n+2;}", "Legacy.gv");
        byte[] sealedPure = GiveModule.Create("Legacy", [pureLibrary]).Write();
        Check(!JsonDocument.Parse(sealedPure).RootElement.TryGetProperty("reads", out _),
            "old pure pin gained read surface");
        Check(GiveModule.Read(sealedPure, Pin(sealedPure)).Write().SequenceEqual(sealedPure),
            "old pure pin changed");
        SourceText archived = Carrier("namespace Carrier;public int Quote(int ticket,int rate){return ticket+rate;}");
        Check(Pin(GiveModule.Create("Carrier", [archived]).Write()) ==
            "319add38c5b8423827e01122a67503614cc9876733824d3d50f90026abe427de",
            "stage39k pure module bytes changed");
    }
}
