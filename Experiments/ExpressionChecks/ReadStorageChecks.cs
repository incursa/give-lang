// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// The split library is the accepted control. A combined private array and
// declared read must keep its array ownership and demand rules if admitted.
internal static class ReadStorageChecks
{
    private const string CatalogCode = """
        namespace Catalog;
        private const int[] Fees = Append(Append(int[](), 4), 8);
        public int Fee(int zone) { return Fees[zone - 1]; }
        """;
    private const string SplitCarrierCode = """
        namespace Carrier;
        import Catalog;
        read int Rate(int zone);
        public int Quote(int zone) requires (zone > 0) {
            var fee = Fee(zone);
            return if (zone == 1) { fee } else { fee + Rate(zone) };
        }
        """;
    private const string CombinedCode = """
        namespace Carrier;
        read int Rate(int zone);
        private const int[] Fees = Append(Append(int[](), 4), 8);
        public int Quote(int zone) requires (zone > 0) {
            var fee = Fees[zone - 1];
            return if (zone == 1) { fee } else { fee + Rate(zone) };
        }
        """;
    private const string ClientCode = "namespace Client;import Carrier;public int main(int zone){return Quote(zone);}";
    private static readonly HostBinding Rate = new(new("host.Carrier.Rate", ["int"], "int", Effect.Read));

    private static SourceText Catalog() => new(CatalogCode, "Catalog.gv");
    private static SourceText SplitCarrier() => new(SplitCarrierCode, "Carrier.gv");
    private static SourceText Combined(string code = CombinedCode) => new(code, "Carrier.gv");
    private static SourceText Client(string code = ClientCode) => new(code, "Client.gv");
    private static string Pin(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Read storage: " + reason);
    }
    private static void Reject(Action action, string reason, string? diagnostic = null)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            Check(diagnostic == null || error.Message.Contains(diagnostic, StringComparison.Ordinal),
                reason + " was refused for another reason: " + error.Message);
            return;
        }
        throw new Exception("Read storage accepted " + reason);
    }

    private static void Baseline()
    {
        SourceText catalog = Catalog(), carrier = SplitCarrier(), client = Client();
        byte[] catalogBytes = GiveModule.Create("Catalog", [catalog]).Write();
        Check(Pin(catalogBytes) == "472b7f074209a83dcd43e4fcc93bb0fea812fb75de6de4a1d6390612675be05c",
            "historical pure catalog pin changed");
        var catalogPin = GiveModule.Read(catalogBytes, Pin(catalogBytes));
        Check(!JsonDocument.Parse(catalogBytes).RootElement.TryGetProperty("reads", out _),
            "pure catalog gained authority");
        byte[] carrierBytes = GiveModule.CreateWithImports("Carrier", [carrier], [catalogPin], new()).Write();
        var modules = GiveModule.ReadMany([(carrierBytes, Pin(carrierBytes)),
            (catalogBytes, Pin(catalogBytes))], new());
        byte[] source = new GivePackage([catalog, carrier, client], entries: ["Client.main"]).Model.Write();
        byte[] pinned = new GivePackage([client], modules: modules, entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(pinned), "split source/pin parity");
        Exercise(EntryPackage.Read(pinned), "split");
    }

    public static void Run()
    {
        Baseline();
        CombinedModule();
        SeparateFiles();
        FailureOrder();
        LocalAndGuards();
        Console.WriteLine("PASS read with private array, split control, demand, bounds and guards");
    }

    private static void CombinedModule()
    {
        SourceText carrier = Combined(), client = Client();
        byte[] moduleBytes = GiveModule.Create("Carrier", [carrier]).Write();
        using (var json = JsonDocument.Parse(moduleBytes))
        {
            var reads = json.RootElement.GetProperty("reads");
            Check(json.RootElement.GetProperty("schema").GetString() == "give.module.v35",
                "combined read/storage version");
            Check(reads.GetArrayLength() == 1 &&
                reads[0].GetProperty("name").GetString() == "host.Carrier.Rate" &&
                reads[0].GetProperty("effect").GetString() == "read", "combined read inventory");
        }
        var pin = GiveModule.Read(moduleBytes, Pin(moduleBytes));
        Check(moduleBytes.SequenceEqual(pin.Write()), "combined pin round trip");
        Mutate(moduleBytes, doc => doc["schema"] = "give.module.v33", "read array old tag", "GV2129");
        Mutate(moduleBytes, doc => doc["reads"]![0]!["effect"] = "pure", "forged read effect");
        Mutate(moduleBytes, doc => doc["reads"]![0]!["name"] = "host.Other.Rate", "forged read owner");
        Mutate(moduleBytes, doc => doc.AsObject().Remove("reads"), "missing read inventory");
        Reject(() => GiveModule.Read(moduleBytes, new string('0', 64)), "changed pin");
        byte[] source = new GivePackage([carrier, client], entries: ["Client.main"]).Model.Write();
        byte[] pinned = new GivePackage([client], modules: [pin], entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(pinned), "combined source/pin parity");
        Exercise(EntryPackage.Read(pinned), "combined");
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(client), [pin]), "read module scalar relocation");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [client],
            modules: [pin], entries: ["Client.main"]), "legacy read module");
        Reject(() => new GivePackage([Client("namespace Client;import Carrier;public int main(){return Fees[0];}")],
            modules: [pin], entries: ["Client.main"]), "private array escape", "MS5105");
    }

    private static void Exercise(EntryPackage package, string label)
    {
        Reject(() => package.Link(["Client.main"], []), label + " missing read grant");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Carrier.Rate", ["int"], "long", Effect.Read))]),
            label + " wrong read grant");
        var linked = package.Link(["Client.main"], [Rate])["Client.main"];
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var runner = new EntryRunner(linked, (_, args) => { calls++; return (int)args[0] + 4; });
            object Run(int zone) => checkedRun ? runner.RunChecked([zone]) : runner.Run([zone]);
            Check(Run(1).Equals(4) && calls == 0, label + " skipped read");
            Check(Run(2).Equals(14) && calls == 1, label + " selected read");
            try { _ = Run(0); throw new Exception("lost contract"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
            Check(calls == 1, label + " invalid input read");
            try { _ = Run(3); throw new Exception("lost bounds"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Bounds) { }
            // Fee(zone) and Rate(zone) are independent selected operands. A
            // bounds fault cannot retract a read that was already admitted.
            Check(calls == 2, label + " independent bounds/read demand");
        }
        var waiting = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int admitted = 0;
        var asynchronous = new AsyncEntryRunner(linked, (_, _, _) => { admitted++; return waiting.Task; });
        var task = asynchronous.RunCheckedAsync([2]);
        Check(admitted == 1 && !task.IsCompleted, label + " held selected read");
        waiting.SetResult(6);
        Check(task.GetAwaiter().GetResult().Equals(14), label + " held settlement");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { _ = asynchronous.RunAsync([2], canceled.Token).GetAwaiter().GetResult();
            throw new Exception("lost cancellation"); }
        catch (OperationCanceledException) { }
        Check(admitted == 1, label + " canceled admission");
        using var activeStop = new CancellationTokenSource();
        var activePending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int activeCalls = 0;
        var activeRunner = new AsyncEntryRunner(linked, (_, _, token) => {
            activeCalls++;
            token.Register(() => activePending.TrySetCanceled(token));
            return activePending.Task;
        });
        Task<object> active = activeRunner.RunCheckedAsync([2], activeStop.Token);
        Check(activeCalls == 1 && !active.IsCompleted, label + " active read admission");
        activeStop.Cancel();
        try { _ = active.GetAwaiter().GetResult(); throw new Exception("lost active cancellation"); }
        catch (OperationCanceledException) { }
        Check(activeCalls == 1 && activePending.Task.IsCompleted, label + " active read cleanup");
    }

    private static void SeparateFiles()
    {
        SourceText hook = new("namespace Carrier; read int Rate(int zone);private int Local(int zone){return Rate(zone);}", "Hooks.gv");
        SourceText storage = Combined("""
            namespace Carrier;
            private const int[] Fees = Append(Append(int[](), 4), 8);
            private int GetFee(int zone) { return Fees[zone - 1]; }
            public int Quote(int zone) requires (zone > 0) {
                var fee = GetFee(zone);
                return if (zone == 1) { fee } else { fee + Rate(zone) };
            }
            """);
        byte[] first = GiveModule.Create("Carrier", [hook, storage]).Write();
        byte[] reversed = GiveModule.Create("Carrier", [storage, hook]).Write();
        Check(first.SequenceEqual(reversed), "file order changed combined pin");
        var sealedModule = GiveModule.Read(first, Pin(first));
        byte[] source = new GivePackage([hook, storage, Client()], entries: ["Client.main"]).Model.Write();
        byte[] pinned = new GivePackage([Client()], modules: [sealedModule], entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(pinned), "split physical files changed runtime bytes");
        Exercise(EntryPackage.Read(pinned), "separate files");
        Reject(() => new GivePackage([Client(
            "namespace Client;import Carrier;public int main(int zone){return GetFee(zone);}")],
            modules: [sealedModule], entries: ["Client.main"]), "private scalar getter escaped");

        SourceText dormant = Combined("""
            namespace Carrier;
            private const int[] Fees = Append(int[](), 4);
            public int Quote(int zone) { return Fees[0]; }
            """);
        byte[] dormantBytes = GiveModule.Create("Carrier", [hook, dormant]).Write();
        var dormantPin = GiveModule.Read(dormantBytes, Pin(dormantBytes));
        byte[] direct = new GivePackage([hook, dormant, Client()], entries: ["Client.main"]).Model.Write();
        var app = new GivePackage([Client()], modules: [dormantPin], entries: ["Client.main"]).Model;
        Check(direct.SequenceEqual(app.Write()) && app.Analyze("Client.main").Requirements.IsEmpty,
            "dormant declared read gained a selected grant");
        var runner = new EntryRunner(app.Link(["Client.main"], [])["Client.main"],
            (_, _) => throw new Exception("dormant read started"));
        Check(runner.RunChecked([1]).Equals(4) && runner.Run([1]).Equals(4),
            "dormant hook changed scalar getter");
        Reject(() => GiveModule.Create("Carrier", [new SourceText(
            "namespace Carrier;ordered ledger int Save(int n);private int Local(int n){return Save(n);}", "Hooks.gv"), storage]),
            "ordered hook separated from storage");
    }

    private static void FailureOrder()
    {
        SourceText carrier = Combined("""
            namespace Carrier;
            read int Rate(int value);
            private const int[] Fees = Append(Append(int[](), 4), 8);
            public int Quote(int zone) { return Rate(Fees[zone - 1]); }
            """);
        byte[] bytes = GiveModule.Create("Carrier", [carrier]).Write();
        var pin = GiveModule.Read(bytes, Pin(bytes));
        var app = new GivePackage([Client()], modules: [pin], entries: ["Client.main"]).Model;
        int calls = 0;
        var route = app.Link(["Client.main"], [Rate])["Client.main"];
        var runner = new EntryRunner(route, (_, args) => { calls++; Check((int)args[0] == 8,
            "prerequisite value"); return 9; });
        try { _ = runner.RunChecked([3]); throw new Exception("lost prerequisite bounds"); }
        catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Bounds) { }
        Check(calls == 0, "read admitted after failed prerequisite");
        Check(runner.Run([2]).Equals(9) && calls == 1, "dependent read not admitted");

        byte[] independentBytes = GiveModule.Create("Carrier", [Combined()]).Write();
        var independentPin = GiveModule.Read(independentBytes, Pin(independentBytes));
        var independent = new GivePackage([Client()], modules: [independentPin],
            entries: ["Client.main"]).Model;
        var failure = new IOException("supplier failed");
        int attempted = 0;
        var failed = new EntryRunner(independent.Link(["Client.main"], [Rate])["Client.main"],
            (_, _) => { attempted++; throw failure; });
        Check(failed.Run([1]).Equals(4) && attempted == 0, "skipped faulting supplier");
        try { _ = failed.RunChecked([2]); throw new Exception("lost provider failure"); }
        catch (IOException error) when (ReferenceEquals(error, failure)) { }
        Check(attempted == 1, "faulted selected supplier count");
    }

    private static void Mutate(byte[] data, Action<JsonNode> edit, string reason,
        string? diagnostic = null)
    {
        var document = JsonNode.Parse(data)!;
        edit(document);
        byte[] changed = JsonSerializer.SerializeToUtf8Bytes(document);
        Reject(() => GiveModule.Read(changed, Pin(changed)), reason, diagnostic);
    }

    private static void LocalAndGuards()
    {
        SourceText local = Combined("""
            namespace Carrier;
            read int Rate(int zone);
            public int Quote(int zone) requires (zone > 0) {
                var fees = Append(Append(int[](), 4), 8);
                return if (zone == 1) { fees[0] } else { fees[zone - 1] + Rate(zone) };
            }
            """);
        byte[] localBytes = GiveModule.Create("Carrier", [local]).Write();
        var localPin = GiveModule.Read(localBytes, Pin(localBytes));
        Check(new GivePackage([local, Client()], entries: ["Client.main"]).Model.Write()
            .SequenceEqual(new GivePackage([Client()], modules: [localPin], entries: ["Client.main"]).Model.Write()),
            "local array source/pin parity");
        SourceText unused = Combined("""
            namespace Carrier;
            read int Rate(int zone);
            private const int[] Fees = Append(int[](), 4);
            public int Quote(int zone) { return Fees[0]; }
            """);
        byte[] unusedBytes = GiveModule.Create("Carrier", [unused]).Write();
        var unusedPin = GiveModule.Read(unusedBytes, Pin(unusedBytes));
        var app = new GivePackage([Client()], modules: [unusedPin], entries: ["Client.main"]).Model;
        Check(app.Analyze("Client.main").Requirements.IsEmpty, "unused declared read gained demand");
        Reject(() => GiveModule.Create("Carrier", [Combined(CombinedCode +
            "private int Bad(){return Fees[\"bad\"];}")]), "dormant malformed array access", "GV");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            private const int X = Rate(1);
            public int Quote(){return X;}
            """)]), "read in constant", "GV2015");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            public record Leaky{int[] values;}
            public int Quote(int zone){return Rate(zone);}
            """)]), "public array storage", "GV4011");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            ordered ledger int Save(int value);
            public int Quote(int zone){return Save(Rate(zone));}
            """)]), "ordered hook in read library", "GV4003");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            private const int[] Fees = Append(int[](), Rate(1));
            public int Quote(){return Fees[0];}
            """)]), "read in array initializer", "GV2015");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read Coin Fetch(int zone);
            private record Coin { int value; }
            private const int[] Fees = Append(int[](), 4);
            public int Quote(int zone){return Fees[0];}
            """)]), "nominal host port", "GV4002");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Fetch(view data);
            private const int[] Fees = Append(int[](), 4);
            public int Quote(int zone){return Fees[0];}
            """)]), "borrowed host port", "GV4002");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            private record Row { int value; }
            public int Quote(int zone){var rows=Append(Row[](),Row(zone));return rows[0].value+Rate(zone);}
            """)]), "record array in read library", "GV2085");
        Reject(() => GiveModule.Create("Carrier", [Combined("""
            namespace Carrier;
            read int Rate(int zone);
            private const int[] Fees = Append(int[](), 4);
            public int[] Quote(int zone){return Fees;}
            """)]), "public array result", "GV4011");
    }
}
