// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Read-only helpers must keep their source contracts and lazy demand when
// their body is expanded at a call. This is deliberately separate from the
// ordinary ordered-helper and direct-host test suites.
internal static class ReadHelperChecks
{
    private const string Namespace = "Quotes";
    private const string Source = """
        namespace Quotes;
        read int Rate(int zone);
        public record Quote { int ticket; bool available; }
        private Quote Make(int ticket, int zone) requires (ticket > 0 && zone > 0) {
            var raw = if (zone == 1) { 0 } else { Rate(zone) };
            return Quote(ticket, raw >= 0);
        }
        public int Label(int ticket, int zone) { return Make(ticket, zone).ticket; }
        public bool Offered(int ticket, int zone) { return Make(ticket, zone).available; }
        public int Twice(int ticket, int zone) { return (Make(ticket, zone).ticket + Make(ticket, zone).ticket); }
        public bool Both(int ticket, int zone) { return Make(ticket, zone).available && Make(ticket, zone).available; }
        public bool Shared(int ticket, int zone) { var q = Make(ticket, zone); return q.available && q.available; }
        private int Unused(int ignored, int zone) { return Rate(zone); }
        public int Ignore(int zone) { return Unused(1 / 0, zone); }
        """;
    private static readonly HostBinding Rate = new(new("host.Quotes.Rate", ["int"], "int", Effect.Read));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Read helper: " + message);
    }

    private static void Reject(Action action, string code)
    {
        try { action(); }
        catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { return; }
        throw new Exception("Read helper: expected " + code);
    }

    private static EntryPackage Package(string source = Source)
    {
        var model = new GivePackage([new SourceText(source, "Quotes.gv")]).Model;
        var bytes = model.Write();
        var restored = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(restored.Write()), "package round trip");
        return restored;
    }

    private static EntryRunner Sync(EntryPackage package, string route, Func<HostBinding, object[], object> callback) =>
        new(package.Link([Namespace + "." + route], [Rate])[Namespace + "." + route], callback);

    public static void Run()
    {
        DemandAndContracts();
        OccurrencesAndAsync();
        ImportsAndEdits();
        Refusals();
        LegacyBytes();
        Console.WriteLine("PASS read helper projection, occurrence, guard, contract, pin and refusal checks");
    }

    private static void DemandAndContracts()
    {
        var package = Package();
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var label = Sync(package, "Label", (binding, args) => {
                Check(binding.Contract.Name == Rate.Contract.Name && (int)args[0] == 2, "wrong read grant");
                calls++;
                return -1;
            });
            object Label(int ticket, int zone) => checkedRun
                ? label.RunChecked([ticket, zone]) : label.Run([ticket, zone]);
            Check(Label(42, 2).Equals(42) && calls == 0, "ticket projection forced Rate");
            Check(Label(42, 1).Equals(42) && calls == 0, "local ticket projection forced Rate");
            try { _ = Label(0, 2); throw new Exception("accepted bad contract"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
            Check(calls == 0, "invalid input entered host");

            calls = 0;
            var offered = Sync(package, "Offered", (binding, args) => {
                Check(binding.Contract.Name == Rate.Contract.Name && (int)args[0] == 2, "wrong read input");
                calls++;
                return -1;
            });
            object Offered(int zone) => checkedRun
                ? offered.RunChecked([42, zone]) : offered.Run([42, zone]);
            Check(Offered(1).Equals(true) && calls == 0, "selected local zone invoked host");
            Check(Offered(2).Equals(false) && calls == 1, "remote zone read count/value");
            try { _ = checkedRun ? offered.RunChecked([42, 0]) : offered.Run([42, 0]);
                throw new Exception("accepted bad offer contract"); }
            catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
            Check(calls == 1, "invalid offer entered host");
        }
        Reject(() => package.Link(["Quotes.Offered"], []), "host.Quotes.Rate");
        Reject(() => package.Link(["Quotes.Offered"],
            [new HostBinding(new("host.Quotes.Rate", [], "int", Effect.Read))]), "host.Quotes.Rate");
    }

    private static void OccurrencesAndAsync()
    {
        var package = Package();
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var twice = Sync(package, "Twice", (_, _) => { calls++; return calls; });
            object result = checkedRun ? twice.RunChecked([5, 2]) : twice.Run([5, 2]);
            Check(result.Equals(10) && calls == 0, "two projected tickets forced reads");
            var both = Sync(package, "Both", (_, _) => { calls++; return calls == 1 ? -1 : 1; });
            object chosen = checkedRun ? both.RunChecked([5, 2]) : both.Run([5, 2]);
            Check(chosen.Equals(false) && calls == 1, "short circuit visited second occurrence");
            var positive = Sync(package, "Both", (_, _) => { calls++; return 1; });
            chosen = checkedRun ? positive.RunChecked([5, 2]) : positive.Run([5, 2]);
            Check(chosen.Equals(true) && calls == 3, "distinct helper occurrences merged");
            var shared = Sync(package, "Shared", (_, _) => { calls++; return 1; });
            chosen = checkedRun ? shared.RunChecked([5, 2]) : shared.Run([5, 2]);
            Check(chosen.Equals(true) && calls == 4, "one helper occurrence read twice");
            var ignored = Sync(package, "Ignore", (_, _) => { calls++; return 9; });
            object value = checkedRun ? ignored.RunChecked([2]) : ignored.Run([2]);
            Check(value.Equals(9) && calls == 5, "unused helper parameter forced fault");
        }
        var link = package.Link(["Quotes.Offered"], [Rate])["Quotes.Offered"];
        foreach (bool checkedRun in new[] { false, true })
        {
            int calls = 0;
            var pending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new AsyncEntryRunner(link, (_, _, _) => { calls++; return pending.Task; });
            Task<object> run = checkedRun ? runner.RunCheckedAsync([5, 2]) : runner.RunAsync([5, 2]);
            Check(calls == 1 && !run.IsCompleted, "held read did not suspend once");
            pending.SetResult(-1);
            Check(run.GetAwaiter().GetResult().Equals(false) && calls == 1, "held read result");
            Check((checkedRun ? runner.RunCheckedAsync([5, 1]) : runner.RunAsync([5, 1]))
                .GetAwaiter().GetResult().Equals(true) && calls == 1, "skipped async read");
            var failure = new IOException("provider");
            var failed = new AsyncEntryRunner(link, (_, _, _) => Task.FromException<object>(failure));
            try { _ = (checkedRun ? failed.RunCheckedAsync([5, 2]) : failed.RunAsync([5, 2])).GetAwaiter().GetResult();
                throw new Exception("lost provider failure"); }
            catch (IOException e) when (ReferenceEquals(e, failure)) { }
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var canceled = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("admitted canceled read"));
            try { _ = (checkedRun ? canceled.RunCheckedAsync([5, 2], stop.Token) :
                canceled.RunAsync([5, 2], stop.Token)).GetAwaiter().GetResult();
                throw new Exception("lost cancellation"); }
            catch (OperationCanceledException) { }
            using var activeStop = new CancellationTokenSource();
            var activePending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            int admitted = 0;
            var active = new AsyncEntryRunner(link, (_, _, token) => {
                admitted++;
                token.Register(() => activePending.TrySetCanceled(token));
                return activePending.Task;
            });
            Task<object> activeRun = checkedRun ? active.RunCheckedAsync([5, 2], activeStop.Token) :
                active.RunAsync([5, 2], activeStop.Token);
            Check(admitted == 1 && !activeRun.IsCompleted, "active read did not suspend");
            activeStop.Cancel();
            try { _ = activeRun.GetAwaiter().GetResult(); throw new Exception("lost active cancellation"); }
            catch (OperationCanceledException) { }
            Check(admitted == 1 && activePending.Task.IsCompleted, "active read cleanup");
        }
    }

    private static void ImportsAndEdits()
    {
        const string libA = """
            namespace Supplier;
            read int Rate(int n);
            public int Fetch(int n) requires (n > 0) { return Rate(n); }
            """;
        const string client = "namespace Buyer;import Supplier;public int main(int n){return Fetch(n);}";
        SourceText buyer = new(client, "Buyer.gv");
        SourceText initial = new(libA, "Supplier.gv");
        byte[] source = new GivePackage([initial, buyer], entries: ["Buyer.main"]).Model.Write();
        int calls = 0;
        var grant = new HostBinding(new("host.Supplier.Rate", ["int"], "int", Effect.Read));
        var run = new EntryRunner(EntryPackage.Read(source).Link(["Buyer.main"], [grant])["Buyer.main"],
            (_, args) => { calls++; return (int)args[0] + 2; });
        Check(run.RunChecked([3]).Equals(5) && run.Run([3]).Equals(5) && calls == 2,
            "qualified import read");
        try { _ = run.Run([0]); throw new Exception("lost imported contract"); }
        catch (Exception e) when (ScalarRunner.Classify(e) == ScalarFailure.Contract) { }
        Check(calls == 2, "invalid import invoked provider");
        var changed = new SourceText(libA.Replace("return Rate(n);", "return Rate(n) + 1;"), "Supplier.gv");
        var warm = new GivePackage([changed, buyer], previous: new GivePackage([initial, buyer]),
            entries: ["Buyer.main"]);
        var cold = new GivePackage([changed, buyer], entries: ["Buyer.main"]);
        Check(warm.Model.Write().SequenceEqual(cold.Model.Write()) && !source.SequenceEqual(cold.Model.Write()),
            "stale read helper body or warm/cold mismatch");
        var edited = new EntryRunner(cold.Model.Link(["Buyer.main"], [grant])["Buyer.main"],
            (_, args) => (int)args[0] + 2);
        Check(edited.Run([3]).Equals(6), "edited read helper replay");

        // Sealed modules remain pure. The read belongs to editable Client,
        // while an imported, sealed tariff helper has the same source binding.
        SourceText tariff = new("namespace Tariff;public int Fee(int n){return n+2;}", "Tariff.gv");
        SourceText consumer = new("""
            namespace Client;
            import Tariff;
            read int Rate(int n);
            private int Fetch(int n) { return Rate(n) + Fee(n); }
            public int main(int n) { return Fetch(n); }
            """, "Client.gv");
        byte[] pinBytes = GiveModule.Create("Tariff", [tariff]).Write();
        var pin = GiveModule.Read(pinBytes, Convert.ToHexStringLower(SHA256.HashData(pinBytes)));
        byte[] full = new GivePackage([tariff, consumer], entries: ["Client.main"]).Model.Write();
        byte[] linked = new GivePackage([consumer], modules: [pin], entries: ["Client.main"]).Model.Write();
        Check(full.SequenceEqual(linked), "pure sealed import changed read helper body");
        var localGrant = new HostBinding(new("host.Client.Rate", ["int"], "int", Effect.Read));
        var linkedRunner = new EntryRunner(EntryPackage.Read(linked).Link(["Client.main"], [localGrant])["Client.main"],
            (_, args) => (int)args[0] + 3);
        Check(linkedRunner.RunChecked([5]).Equals(15) && linkedRunner.Run([5]).Equals(15),
            "read helper with sealed pure dependency");
    }

    private static void LegacyBytes()
    {
        // Captured on the unmodified stage39k compiler, before read-helper
        // expansion. The new path must leave an ordinary pure image intact.
        SourceText file = new("namespace Legacy;public int main(int n){return n+2;}", "Legacy.gv");
        byte[] bytes = new GivePackage([file]).Model.Write();
        Check(Convert.ToHexStringLower(SHA256.HashData(bytes)) ==
            "c7f6f51081bc554295fd9d04a350412b40d1ed41c0effb8f2345122a45d252f7",
            "ordinary pure image changed");
        var route = EntryPackage.Read(bytes).Link(["Legacy.main"], [])["Legacy.main"];
        var runner = new EntryRunner(route, (_, _) => throw new Exception("unexpected host"));
        Check(runner.Run([5]).Equals(7) && runner.RunChecked([5]).Equals(7), "ordinary pure result");
    }

    private static void Refusals()
    {
        const string start = "namespace Bad;read int Rate(int n);";
        Reject(() => Package(start + "ordered log int Save(int x);" +
            "private int Mixed(int n){var x=Rate(n);return Save(x);}" +
            "public int main(int n){return Mixed(n);}"), "GV4003");
        Reject(() => Package(start + "private int Via(int n){return Rate(n);}" +
            "public int main(int n){return Attempt(Via(n)).error;}"), "GV4003");
        Reject(() => Package(start + "private int Step(int s,int i){return s+Rate(i);}" +
            "public int main(int n){return Fold(n,0,Step);}"), "GV4003");
        Reject(() => Package(start + "private int Via(int n){return Rate(n);}" +
            "record R{int value;requires Good;}private bool Good(int v){return Via(v)>0;}" +
            "public int main(int n){return R(n).value;}"), "GV4003");
    }
}
