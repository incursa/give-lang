// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ReadResultChecks
{
    private const string Id = "private T Id<T>(T value){return value;}";
    private const string ClientCode = "namespace Client;import Carrier;public int main(int zone){return Quote(zone);}";
    private static readonly HostBinding Rate = new(new("host.Carrier.Rate", ["int"], "int", Effect.Read));

    private static SourceText File(string text, string path) => new(text, path);
    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Read result: " + reason);
    }
    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Read result accepted " + reason);
    }
    private static SourceText Carrier(string body) => File("namespace Carrier;read int Rate(int zone);" + Id +
        "public int Quote(int zone) requires (zone>0){" + body + "}", "Carrier.gv");
    private static SourceText Client(string code = ClientCode) => File(code, "Client.gv");

    public static void Run()
    {
        SourceControl();
        Refusals();
        OrderedResult();
        PeerFiles();
        ImportedTemplate();
        OccurrencesAndAliases();
        KnownHit();
        WarmEdits();
        ModuleParity();
        Console.WriteLine("PASS inferred read result into generic helper");
    }

    private static void SourceControl()
    {
        var inferred = Carrier("return if(zone==1){0}else{Id(Rate(zone))};");
        var explicitCall = Carrier("return if(zone==1){0}else{Id<int>(Rate(zone))};");
        var client = Client();
        byte[] explicitPin = GiveModule.Create("Carrier", [explicitCall]).Write();
        Check(Pin(explicitPin) == "defc1b90c514237a216389e629ff9478a4215edde4b5f4a00a8df4a2b60f5728",
            "historical explicit read pin changed");
        byte[] expected = new GivePackage([explicitCall, client], entries: ["Client.main"]).Model.Write();
        byte[] actual = new GivePackage([inferred, client], entries: ["Client.main"]).Model.Write();
        Check(actual.SequenceEqual(expected), "inferred and explicit selected-entry model differ");
        var syntax = SyntaxTree.ParseGiveText(inferred);
        Check(syntax.ToFullString() == inferred.Text &&
            syntax.Root.DescendantNodes().OfType<InvocationSyntax>().Any(call =>
                call.Name.Text == "Id" && call.TypeArgument == null),
            "inference mutated source syntax");
        var package = EntryPackage.Read(actual);
        Reject(() => package.Link(["Client.main"], []), "missing read grant");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Carrier.Rate", ["int"], "bool", Effect.Read))]), "wrong result grant");
        Reject(() => package.Link(["Client.main"],
            [new HostBinding(new("host.Carrier.Rate", ["int"], "int", Effect.Pure))]), "wrong effect grant");
        var route = package.Link(["Client.main"], [Rate])["Client.main"];
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var runner = new EntryRunner(route, (_, args) => { calls++; return (int)args[0] + 10; });
            object Run(int zone) => checkedRun ? runner.RunChecked([zone]) : runner.Run([zone]);
            Check(Run(1).Equals(0) && calls == 0, "false branch called read");
            Check(Run(2).Equals(12) && calls == 1, "selected inferred read result");
            try { _ = Run(0); throw new Exception("lost contract"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
            Check(calls == 1, "invalid input called read");
        }
        var failure = new IOException("read failed");
        int started = 0;
        var throwing = new EntryRunner(route, (_, _) => { started++; throw failure; });
        Check(throwing.RunChecked([1]).Equals(0) && started == 0,
            "unselected inferred read fault escaped");
        try { _ = throwing.Run([2]); throw new Exception("lost selected fault"); }
        catch (IOException error) when (ReferenceEquals(error, failure)) { }
        Check(started == 1, "selected inferred read fault count");

        var direct = new GivePackage([Carrier("return Id(Rate(zone));"), client],
            entries: ["Client.main"]).Model;
        var typedLocal = new GivePackage([Carrier("int amount=Rate(zone);return Id(amount);"), client],
            entries: ["Client.main"]).Model;
        var directNeeds = direct.Analyze("Client.main").Requirements;
        var localNeeds = typedLocal.Analyze("Client.main").Requirements;
        Check(directNeeds.Length == 1 && localNeeds.Length == 1 &&
            directNeeds[0].Name == localNeeds[0].Name &&
            directNeeds[0].Inputs.SequenceEqual(localNeeds[0].Inputs) &&
            directNeeds[0].Output == localNeeds[0].Output &&
            directNeeds[0].Effect == localNeeds[0].Effect,
            "typed local changed read requirements");
        foreach (var model in new[] { direct, typedLocal })
        {
            int localCalls = 0;
            var localRoute = EntryPackage.Read(model.Write()).Link(["Client.main"], [Rate])["Client.main"];
            var localRunner = new EntryRunner(localRoute, (_, args) => { localCalls++; return (int)args[0] + 1; });
            Check(localRunner.RunChecked([2]).Equals(3) && localCalls == 1,
                "typed local and direct read results differ");
        }
    }

    private static void Refusals()
    {
        Reject(() => new GivePackage([Carrier("return Id(Rate());"), Client()],
            entries: ["Client.main"]), "read wrong arity");
        Reject(() => new GivePackage([Carrier("return Id(Rate(zone,zone));"), Client()],
            entries: ["Client.main"]), "read extra argument");
        Reject(() => new GivePackage([Carrier("return Id(Missing(zone));"), Client()],
            entries: ["Client.main"]), "unresolved read evidence");
        Reject(() => new GivePackage([File("namespace Carrier;read int Rate(int n);read int Rate(int m);" + Id +
            "public int Quote(int n){return Id(Rate(n));}", "Carrier.gv"), Client()],
            entries: ["Client.main"]), "ambiguous read declarations");
        Reject(() => new GivePackage([File("namespace Carrier;read int Rate(int n);private int Rate(int n){return n;}" + Id +
            "public int Quote(int n){return Id(Rate(n));}", "Carrier.gv"), Client()],
            entries: ["Client.main"]), "read/local function collision");
        Reject(() => new GivePackage([Carrier("return zone;"), Client(
            "namespace Client;import Carrier;private T Id<T>(T x){return x;}" +
            "public int main(int zone){return Id(Rate(zone));}")], entries: ["Client.main"]),
            "foreign private hook inferred");
    }

    private static void OrderedResult()
    {
        var carrier = File("namespace Carrier;ordered ledger int Rate(int n);" + Id +
            "public int Quote(int n){return Id(Rate(n));}", "Carrier.gv");
        var package = EntryPackage.Read(new GivePackage([carrier, Client()], entries: ["Client.main"]).Model.Write());
        var claim = package.Analyze("Client.main").Requirements.Single();
        Check(claim.Effect == Effect.Ordered && claim.Resource == "ledger", "inference lost the ordered claim");
        Reject(() => package.Link(["Client.main"], [Rate]), "read grant for an ordered result");
        var wrong = new HostBinding(new("host.Carrier.Rate", ["int"], "int", Effect.Ordered, "other"), "book");
        Reject(() => package.Link(["Client.main"], [wrong]), "wrong resource for an ordered result");
        var grant = new HostBinding(new("host.Carrier.Rate", ["int"], "int", Effect.Ordered, "ledger"), "book");
        var route = package.Link(["Client.main"], [grant])["Client.main"];
        int calls = 0;
        var runner = new EntryRunner(route, (_, args) => { calls++; return (int)args[0] + 1; });
        Check(runner.RunChecked([2]).Equals(3) && calls == 1, "checked ordered result");
        Check(runner.Run([3]).Equals(4) && calls == 2, "guided ordered result");
    }

    private static void PeerFiles()
    {
        SourceText hook = File("namespace Carrier;read int Rate(int zone);private int Touch(int n){return Rate(n);}",
            "Hook.gv");
        SourceText body = File("namespace Carrier;" + Id +
            "public int Quote(int zone) requires(zone>0){return if(zone==1){0}else{Id(Rate(zone))};}", "Quote.gv");
        SourceText explicitBody = File(body.Text.Replace("Id(Rate(zone))", "Id<int>(Rate(zone))",
            StringComparison.Ordinal), body.Path);
        byte[] inferred = new GivePackage([hook, body, Client()], entries: ["Client.main"]).Model.Write();
        byte[] explicitModel = new GivePackage([hook, explicitBody, Client()], entries: ["Client.main"]).Model.Write();
        Check(inferred.SequenceEqual(explicitModel), "peer read evidence differs from explicit");
        byte[] moduleBytes = GiveModule.Create("Carrier", [hook, body]).Write();
        Check(moduleBytes.SequenceEqual(GiveModule.Create("Carrier", [body, hook]).Write()),
            "peer file order changed pin");
        var pin = GiveModule.Read(moduleBytes, Pin(moduleBytes));
        Check(inferred.SequenceEqual(new GivePackage([Client()], modules: [pin],
            entries: ["Client.main"]).Model.Write()), "peer read result source/pin parity");
        var previous = new GivePackage([hook, body, Client()], entries: ["Client.main"]);
        SourceText changedHook = File("namespace Carrier;read bool Rate(int zone);" +
            "private bool Touch(int n){return Rate(n);}", hook.Path);
        SourceText changedBody = File("namespace Carrier;" + Id +
            "public bool Quote(int zone){return Id(Rate(zone));}", body.Path);
        SourceText changedClient = Client("namespace Client;import Carrier;" +
            "public bool main(int zone){return Quote(zone);}");
        byte[] cold = new GivePackage([changedHook, changedBody, changedClient],
            entries: ["Client.main"]).Model.Write();
        byte[] warm = new GivePackage([changedHook, changedBody, changedClient], previous,
            entries: ["Client.main"]).Model.Write();
        Check(cold.SequenceEqual(warm), "peer hook edit retained old result evidence");
        byte[] changedModule = GiveModule.Create("Carrier", [changedHook, changedBody]).Write();
        var changedPin = GiveModule.Read(changedModule, Pin(changedModule));
        Check(cold.SequenceEqual(new GivePackage([changedClient], modules: [changedPin],
            entries: ["Client.main"]).Model.Write()), "changed peer hook source/pin mismatch");
    }

    private static void ImportedTemplate()
    {
        SourceText pure = File("namespace Pure;public T Id<T>(T value){return value;}", "Pure.gv");
        SourceText carrier = File("namespace Carrier;import Pure;read int Rate(int zone);" +
            "public int Quote(int zone){return Id(Rate(zone));}", "Carrier.gv");
        SourceText explicitCarrier = File(carrier.Text.Replace("Id(Rate(zone))", "Id<int>(Rate(zone))",
            StringComparison.Ordinal), carrier.Path);
        byte[] pureBytes = GiveModule.Create("Pure", [pure]).Write();
        var purePin = GiveModule.Read(pureBytes, Pin(pureBytes));
        byte[] inferred = new GivePackage([pure, carrier, Client()], entries: ["Client.main"]).Model.Write();
        byte[] explicitModel = new GivePackage([pure, explicitCarrier, Client()],
            entries: ["Client.main"]).Model.Write();
        Check(inferred.SequenceEqual(explicitModel), "imported template/read inference differs from explicit");
        byte[] carrierBytes = GiveModule.CreateWithImports("Carrier", [carrier], [purePin], new()).Write();
        var modules = GiveModule.ReadMany([(carrierBytes, Pin(carrierBytes)),
            (pureBytes, Pin(pureBytes))], new());
        Check(inferred.SequenceEqual(new GivePackage([Client()], modules: modules,
            entries: ["Client.main"]).Model.Write()), "imported template/read source-pin mismatch");
    }

    private static void OccurrencesAndAliases()
    {
        SourceText inferred = Carrier("var first=Id(Rate(zone));var second=Id(Rate(zone));return first+second;");
        SourceText explicitCall = Carrier("var first=Id<int>(Rate(zone));var second=Id<int>(Rate(zone));return first+second;");
        byte[] graph = new GivePackage([inferred, Client()], entries: ["Client.main"]).Model.Write();
        Check(graph.SequenceEqual(new GivePackage([explicitCall, Client()], entries: ["Client.main"]).Model.Write()),
            "two inferred read occurrences differ from explicit");
        int calls = 0;
        var route = EntryPackage.Read(graph).Link(["Client.main"], [Rate])["Client.main"];
        var runner = new EntryRunner(route, (_, args) => { calls++; return (int)args[0]; });
        Check(runner.RunChecked([2]).Equals(4) && calls == 2, "distinct read visits collapsed");

        SourceText alias = File("namespace Carrier;read string Rate(int zone);" + Id +
            "public string Quote(int zone){return Id(Rate(zone));}", "Carrier.gv");
        SourceText explicitAlias = File(alias.Text.Replace("Id(Rate(zone))", "Id<string>(Rate(zone))",
            StringComparison.Ordinal), alias.Path);
        SourceText client = Client("namespace Client;import Carrier;public string main(int zone){return Quote(zone);}");
        byte[] inferredAlias = new GivePackage([alias, client], entries: ["Client.main"]).Model.Write();
        Check(inferredAlias.SequenceEqual(new GivePackage([explicitAlias, client],
            entries: ["Client.main"]).Model.Write()), "string alias inferred to wrong type");
        byte[] aliasModule = GiveModule.Create("Carrier", [alias]).Write();
        var aliasPin = GiveModule.Read(aliasModule, Pin(aliasModule));
        Check(inferredAlias.SequenceEqual(new GivePackage([client], modules: [aliasPin],
            entries: ["Client.main"]).Model.Write()), "string alias source/pin mismatch");
        var requirement = new GivePackage([alias, client], entries: ["Client.main"])
            .Model.Analyze("Client.main").Requirements.Single();
        Check(requirement.Output == "text" && requirement.Effect == Effect.Read,
            "string alias changed host result type");
        var aliasRoute = EntryPackage.Read(inferredAlias).Link(["Client.main"],
            [new HostBinding(requirement)])["Client.main"];
        Check(new EntryRunner(aliasRoute, (_, _) => "fare").RunChecked([2]).Equals("fare"),
            "string alias runtime result");
    }

    private static void KnownHit()
    {
        SourceText inferred = File("namespace Carrier;read int Rate(int zone);" + Id +
            "private const int[] Fees=Append(int[](),5);" +
            "public int Quote(int zone) requires(zone>0){return if(zone==1){Fees[0]}else{Id(Rate(zone))};}",
            "Carrier.gv");
        SourceText explicitCall = File(inferred.Text.Replace("Id(Rate(zone))", "Id<int>(Rate(zone))",
            StringComparison.Ordinal), inferred.Path);
        byte[] source = new GivePackage([inferred, Client()], entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(new GivePackage([explicitCall, Client()],
            entries: ["Client.main"]).Model.Write()), "known local hit differs from explicit type");
        byte[] moduleBytes = GiveModule.Create("Carrier", [inferred]).Write();
        var pin = GiveModule.Read(moduleBytes, Pin(moduleBytes));
        Check(source.SequenceEqual(new GivePackage([Client()], modules: [pin],
            entries: ["Client.main"]).Model.Write()), "known local hit source/pin mismatch");
        int calls = 0;
        var route = EntryPackage.Read(source).Link(["Client.main"], [Rate])["Client.main"];
        var runner = new EntryRunner(route, (_, _) => { calls++; return 7; });
        Check(runner.RunChecked([1]).Equals(5) && calls == 0, "known local hit admitted fallback");
        Check(runner.Run([2]).Equals(7) && calls == 1, "fallback after known local miss");
    }

    private static void WarmEdits()
    {
        var oldCarrier = Carrier("return Id(Rate(zone));");
        var oldClient = Client();
        var old = new GivePackage([oldCarrier, oldClient], entries: ["Client.main"]);
        byte[] oldBytes = old.Model.Write();
        SourceText changedCarrier = File("namespace Carrier;read bool Rate(int zone);" + Id +
            "public bool Quote(int zone){return Id(Rate(zone));}", oldCarrier.Path);
        SourceText changedClient = Client("namespace Client;import Carrier;public bool main(int zone){return Quote(zone);}");
        var warm = new GivePackage([changedCarrier, changedClient], old, entries: ["Client.main"]);
        byte[] cold = new GivePackage([changedCarrier, changedClient], entries: ["Client.main"]).Model.Write();
        Check(warm.Model.Write().SequenceEqual(cold), "stale inferred return type after warm edit");
        Check(old.Model.Write().SequenceEqual(oldBytes), "warm edit modified previous package");
        var restored = new GivePackage([oldCarrier, oldClient], warm, entries: ["Client.main"]);
        Check(restored.Model.Write().SequenceEqual(oldBytes), "restored read result changed old model");
        byte[] firstModule = GiveModule.Create("Carrier", [oldCarrier]).Write();
        byte[] changedModule = GiveModule.Create("Carrier", [changedCarrier]).Write();
        Check(!firstModule.SequenceEqual(changedModule), "read return type edit retained old module");
        var newPin = GiveModule.Read(changedModule, Pin(changedModule));
        Check(cold.SequenceEqual(new GivePackage([changedClient], modules: [newPin],
            entries: ["Client.main"]).Model.Write()), "changed read return source/pin mismatch");
        var oldPin = GiveModule.Read(firstModule, Pin(firstModule));
        Check(oldBytes.SequenceEqual(new GivePackage([oldClient], modules: [oldPin],
            entries: ["Client.main"]).Model.Write()), "old read pin changed after warm edit");
        Reject(() => new GivePackage([changedClient], modules: [oldPin],
            entries: ["Client.main"]), "stale return-type pin");
    }

    private static void ModuleParity()
    {
        var inferred = Carrier("return if(zone==1){0}else{Id(Rate(zone))};");
        var client = Client();
        byte[] moduleBytes = GiveModule.Create("Carrier", [inferred]).Write();
        var pin = GiveModule.Read(moduleBytes, Pin(moduleBytes));
        byte[] source = new GivePackage([inferred, client], entries: ["Client.main"]).Model.Write();
        Check(source.SequenceEqual(new GivePackage([client], modules: [pin], entries: ["Client.main"]).Model.Write()),
            "source and pinned read result differ");
    }
}
