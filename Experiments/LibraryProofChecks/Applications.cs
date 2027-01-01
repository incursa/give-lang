// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Proofs;
using Monad.MapExecution;

public static class Applications
{
    private const string Library = """
        namespace Transit;
        public record Chart<K,T> { K[] stops; T[] bays; }
        public int Locate<K,T>(Chart<K,T> c, int n) {
            if (n<0 || n>4) { return -1; }
            return (int)c.stops[n]-1;
        }
        public T Travel<K,T>(Chart<K,T> c, int n, T fallback) {
            var j=Locate<K,T>(c,n);
            return if(j<0){fallback}else{c.bays[j]};
        }
        """;

    // Five stops, three bays. Stops 2 and 4 share a bay. Stop 1 has no service.
    private static string Column(params int[] items) =>
        items.Aggregate("int[]()", (xs, n) => FormattableString.Invariant($"Append({xs},{n})"));
    private static readonly string Bays = Column(0,1,2);
    private static readonly string Stops = Column(3,0,1,2,1);

    private const string Client = """
        namespace City;
        import Transit;
        private const Chart<int,int> Network=Chart<int,int>(
            Append(Append(Append(Append(Append(int[](),3),0),1),2),1),
            Append(Append(Append(int[](),0),1),2));
        private const Chart<int,int> Night=Chart<int,int>(
            Append(Append(Append(Append(Append(int[](),3),0),1),2),1),
            Append(Append(Append(int[](),0),1),77));

        public int Bus(int n){return Travel<int,int>(Network,n,-9);}
        public int Rail(int n){return Travel<int,int>(Night,n,-8);}
        public int Both(int n){return Bus(n)*100+Rail(n);}
        public int Express(int n){
            var c=if(n<0){Night}else{Network};
            return Travel<int,int>(c,0,-7);
        }
        public int Alias(int n){
            var saved=Network;
            var lookup=()=>Travel<int,int>(saved,n,1/0);
            return lookup()+lookup();
        }
        public int Raw(int n){return Network.bays[n];}
        public int Strict(int n){return Network.bays[Locate<int,int>(Network,n)];}
        public int Late(int n){return Travel<int,int>(Network,n,1/0);}
        public int Early(int n){return Bus(6/n);}
        public int Idle(int n){return if(n==0){81}else{Bus(0)};}
        private record Ticket { int stop; requires Valid; }
        private bool Valid(int stop){return stop>0;}
        public int Fare(int n){return Bus(Ticket(n).stop);}
        private record Permit { int stop; int[] entries; requires Active; }
        private bool Active(int stop, int[] entries){return stop>0;}
        public int Board(int n){
            var p=Permit(n,Network.bays);
            var code=Locate<int,int>(Network,n);
            return if(code<0){-9}else{p.entries[code]};
        }
        public int Meter(int n){
            var stop=0;
            for(var i=0;i<n;i++){stop=stop+1;}
            return Bus(stop);
        }
        public int Transfer(int n){
            var total=Bus(0);
            for(var i=0;i<n;i++){total=total+Rail(i);}
            return total;
        }
        public int Trips(int n){
            var total=0;
            for(var i=0;i<n;i++){total=total+Bus(i);}
            return total;
        }
        """;

    private const string Audit = """
        namespace Ledger;
        import City;
        ordered log int Note(int x);
        public int Audit(int n){
            var before=Note(n);
            var after=Note(Bus(n));
            return n;
        }
        """;

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText Load(string file)
        {
            byte[] input = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file));
            return new SourceText(new UTF8Encoding(false, true).GetString(input), file);
        }
        var ordinals = Load("Ordinals.gv");
        var progressions = Load("Progressions.gv");
        var ordinal = new GiveTheorems([ordinals]).Model;
        var predicates = Load("predicates/Predicates.gv");
        var rates = new GiveTheorems([predicates, progressions]).Model;
        var additive = new GiveTheorems([new SourceText("""
            namespace Counting;
            public theorem KeepLeft(int x) proves x+0 == x { by AddZero(x); rewrite forward; }
            """, "Counting.gv")]).Model;
        var lib = new SourceText(Library, "Transit.gv");
        var wire = GiveModule.Create("Transit", [lib]).Write();
        var module = GiveModule.Read(wire, Pin(wire));
        static string Name(string entry) => entry == "Audit" ? "Ledger.Audit" : "City." + entry;

        EntryPackage[] Build(string text, params string[] entries) => Apply(ordinal, text, entries);

        EntryPackage[] Apply(ProofModel proofs, string text, params string[] entries)
        {
            var evidence = proofs.Write();
            var external = ProofModel.Read(evidence);
            Check(Pin(evidence) == Pin(external.Write()), "Proof model changed on external replay");
            var app = new SourceText(text, "City.gv");
            var roots = entries.Select(Name).ToArray();
            SourceText[] files = entries.Contains("Audit") ? [app, new(Audit, "Ledger.gv")] : [app];
            var raw = new GivePackage([.. files, lib], entries: [.. roots]).Model;
            var pinned = new GivePackage([.. files], modules: [module], entries: [.. roots]).Model;
            var original = raw.Write();
            Check(Pin(original) == Pin(pinned.Write()), "Different source and pinned inputs");
            var ordinary = EntryPackage.Read(GiveSpecialization.Apply(raw).Write());
            var bytes = GiveSpecialization.Apply(EntryPackage.Read(pinned.Write()), external).Write();
            var reduced = EntryPackage.Read(bytes);
            Check(bytes.SequenceEqual(reduced.Write()), "Unstable rewrite encoding");
            Check(bytes.SequenceEqual(GiveSpecialization.Apply(raw, proofs).Write()),
                $"Different results for application {Pin(original)} with evidence {Pin(evidence)}");
            Check(bytes.SequenceEqual(GiveSpecialization.Apply(reduced, proofs).Write()), "Second rewrite changed output");
            Check(original.SequenceEqual(raw.Write()) && evidence.SequenceEqual(proofs.Write()), "Changed input");
            Check(reduced.Exports.SequenceEqual(raw.Exports), "Changed public roots");
            foreach (string name in roots)
            {
                var info = reduced.Analyze(name);
                Check(info.Output == "int" && info.Inputs.SequenceEqual(["int"]) &&
                    info.Requirements.Length == (name == Name("Audit") ? 1 : 0), "Changed signature " + name);
            }
            return [raw, ordinary, reduced];
        }

        static ByteConstant[] Columns(EntryPackage p) =>
            [.. p.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity.Bytes).OfType<ByteConstant>()];

        void Pruned(EntryPackage[] versions, int stopBytes = 64, int bayBytes = 56)
        {
            var before = Columns(versions[1]);
            Check(before.Select(c => c.Length).Order().SequenceEqual([bayBytes,stopBytes]), "Expected both transit columns");
            Check(Columns(versions[2]).SequenceEqual([before.Single(c => c.Length == stopBytes)]),
                "Expected only the original stops column after proving the bays read");
        }

        // Exercise visit limits, independently of byte charges and call budgets.
        void Expect(EntryPackage[] versions, string entry, int n, object expected,
            int visits = 0, int limit = 0, int[]? events = null)
        {
            string name = Name(entry);
            var provider = new HostBinding(new("host.Ledger.Note", ["int"], "int", Effect.Ordered, "log"), "test");
            foreach (var model in versions)
            {
                var linked = model.Link([name], events == null ? [] : [provider])[name];
                var seen = new List<int>();
                var runner = new EntryRunner(linked, (binding, args) =>
                {
                    if (binding != provider) throw new Exception("Unexpected provider");
                    seen.Add((int)args[0]);
                    return 0;
                });
                foreach (bool prepared in new[] { false, true })
                {
                    seen.Clear();
                    int count = 0;
                    var quota = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) count++; });
                    object actual;
                    try { actual = prepared ? runner.Run([n], default, quota) : runner.RunChecked([n], default, quota); }
                    catch (IterationLimitException e) when (e.Limit == limit) { actual = typeof(IterationLimitException); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                    Check(actual.Equals(expected) && count == visits && seen.SequenceEqual(events ?? []),
                        $"{name}({n}) prepared={prepared}, expected {expected}, got {actual}, " +
                        $"visits {count}, log [{string.Join(",", seen)}]");
                }
            }
        }

        var bus = Build(Client, "Bus");
        Pruned(bus);
        Check(GiveSpecialization.Apply(bus[0], additive).Write().SequenceEqual(bus[1].Write()),
            "Unrelated proof enabled ordinal rewriting");
        int[] schedule = [-9,2,-9,0,1,0,-9];
        for (int i = 0; i < schedule.Length; i++) Expect(bus, "Bus", i-1, schedule[i]);
        Expect(bus, "Bus", int.MinValue, -9);
        Expect(bus, "Bus", int.MaxValue, -9);

        // Only change the first stop. Reuse the theorem, never a previous
        // site's range witness. A fourth bay is one past the end.
        static string Redirect(int first) => Client.Replace(Stops, Column(first,0,1,2,1));
        var redirected = Build(Redirect(2), "Bus");
        Pruned(redirected);
        Expect(redirected, "Bus", 0, 1);
        var changed = Build(Client.Replace(Bays, Column(0,1,42)), "Bus");
        Expect(changed, "Bus", 0, 42);
        Expect(changed, "Bus", 3, 1);
        var empty = Build(Client.Replace(Bays, "int[]()"), "Bus");
        Expect(empty, "Bus", 0, ScalarFailure.Bounds);
        Expect(empty, "Bus", 1, -9);
        var beyond = Build(Redirect(4), "Bus");
        Expect(beyond, "Bus", 0, ScalarFailure.Bounds);
        Expect(beyond, "Bus", 1, -9);
        var shortRoute = Build(Client.Replace(Stops, Column(3,0,1,2)), "Bus");
        // A missing stop faults while computing the index. The range of
        // successful indices still justifies eliminating the bays read.
        Pruned(shortRoute, 60);
        Expect(shortRoute, "Bus", 4, ScalarFailure.Bounds);
        Expect(shortRoute, "Bus", 5, -9);
        var outside = Build(Redirect(4), "Bus", "Idle", "Early", "Fare");
        Expect(outside, "Bus", 0, ScalarFailure.Bounds);
        Expect(outside, "Bus", 3, 1);
        Expect(outside, "Idle", 0, 81);
        Expect(outside, "Idle", 1, ScalarFailure.Bounds);
        Expect(outside, "Early", 0, ScalarFailure.DivisionByZero);
        Expect(outside, "Fare", 0, ScalarFailure.Contract);
        Expect(outside, "Fare", 3, 1);
        Expect(Build(Redirect(int.MinValue), "Bus"), "Bus", 0, ScalarFailure.Overflow);

        var shared = Build(Client, "Bus", "Rail", "Both");
        Expect(shared, "Bus", 0, 2);
        Expect(shared, "Rail", 0, 77);
        Expect(shared, "Both", 0, 277);
        Expect(shared, "Both", 1, -908);

        var selected = Build(Client, "Express");
        Expect(selected, "Express", -1, 77);
        Expect(selected, "Express", 1, 2);

        var direct = Build(Client, "Bus", "Raw", "Strict");
        Check(Columns(direct[2]).Contains(Columns(bus[1]).Single(c => c.Length == 56)),
            "Another export still needs the bays column");
        Expect(direct, "Bus", 1, -9);
        Expect(direct, "Strict", 1, ScalarFailure.Bounds);
        Expect(direct, "Raw", -1, ScalarFailure.Bounds);
        Expect(direct, "Raw", 2, 2);
        Expect(direct, "Raw", 3, ScalarFailure.Bounds);

        var lazy = Build(Client, "Late");
        Pruned(lazy);
        Expect(lazy, "Late", 0, 2);
        Expect(lazy, "Late", 1, ScalarFailure.DivisionByZero);
        // The identity bytes come from a checked record. Even a proved
        // index must not bypass validation of the selected producer.
        var guarded = Build(Client, "Board");
        Expect(guarded, "Board", -1, -9);
        Expect(guarded, "Board", 0, ScalarFailure.Contract);
        Expect(guarded, "Board", 2, 0);
        var loop = Build(Client, "Trips");
        Expect(loop, "Trips", 0, 0);
        Expect(loop, "Trips", 3, -7, visits: 3, limit: 3);
        Expect(loop, "Trips", 3, typeof(IterationLimitException), visits: 2, limit: 2);
        // The conflicting caller of Travel is reachable only via a step.
        var transfer = Build(Client, "Transfer");
        Expect(transfer, "Transfer", 0, 2);
        Expect(transfer, "Transfer", 1, 79, visits: 1, limit: 1);
        Expect(transfer, "Transfer", 2, typeof(IterationLimitException), visits: 1, limit: 1);
        var ordered = Build(Client, "Bus", "Audit");
        Expect(ordered, "Audit", 0, 0, events: [0,2]);
        Expect(ordered, "Audit", 1, 1, events: [1,-9]);
        Expect(Build(Redirect(4), "Audit"), "Audit", 0, ScalarFailure.Bounds, events: [0]);

        string twice = Column(0,2,4);
        string offset = Column(7,8,9);
        var doubleRates = Client.Replace(Bays, twice);
        var shiftedRates = Client.Replace(Bays, offset);
        var doubled = Apply(rates, doubleRates, "Bus");
        var shifted = Apply(rates, shiftedRates, "Bus");
        Pruned(doubled);
        Pruned(shifted);
        for (int i = 0; i < schedule.Length; i++)
        {
            int row = schedule[i];
            Expect(doubled, "Bus", i-1, row < 0 ? -9 : row+row);
            Expect(shifted, "Bus", i-1, row < 0 ? -9 : row+7);
        }

        void Unchanged(EntryPackage[] versions, string reason) =>
            Check(versions[1].Write().SequenceEqual(versions[2].Write()), "Inapplicable theorem changed " + reason);
        Unchanged(Apply(rates, Client, "Bus"), "ordinal bays");
        Unchanged(Build(doubleRates, "Bus"), "doubled bays");
        var changedRate = doubleRates.Replace(twice, Column(0,2,5));
        var near = Apply(rates, changedRate, "Bus");
        Unchanged(near, "last row");
        Expect(near, "Bus", 0, 5);
        // Even an unreachable final row must satisfy the quantified formula.
        Unchanged(Apply(rates, Redirect(2).Replace(Bays, Column(0,2,5)), "Bus"),
            "unreachable disagreement");

        // The same helper serves two matching columns, but different laws.
        // Its second caller can be hidden behind a loop step or an alias.
        var mixed = doubleRates.Replace(Column(0,1,77), offset);
        var transferRates = Apply(rates, mixed, "Transfer");
        Expect(transferRates, "Transfer", 0, 4);
        Expect(transferRates, "Transfer", 1, 13, visits: 1, limit: 1);
        Expect(transferRates, "Transfer", 2, 5, visits: 2, limit: 2);
        var mixedRoots = Apply(rates, mixed, "Bus", "Rail", "Both", "Alias");
        Expect(mixedRoots, "Bus", 0, 4);
        Expect(mixedRoots, "Rail", 0, 9);
        Expect(mixedRoots, "Both", 0, 409);
        Expect(mixedRoots, "Alias", 0, 8);
        Expect(mixedRoots, "Alias", 1, ScalarFailure.DivisionByZero);

        // The two uses of x in x+x must share the original index producer.
        var metered = Apply(rates, doubleRates, "Meter");
        Expect(metered, "Meter", 3, 2, visits: 3, limit: 3);
        Expect(metered, "Meter", 3, typeof(IterationLimitException), visits: 2, limit: 2);
        var failures = Apply(rates, shiftedRates, "Raw", "Early", "Late", "Board");
        Expect(failures, "Raw", int.MaxValue, ScalarFailure.Bounds);
        Expect(failures, "Early", 0, ScalarFailure.DivisionByZero);
        Expect(failures, "Late", 0, 9);
        Expect(failures, "Late", 1, ScalarFailure.DivisionByZero);
        Expect(failures, "Board", 0, ScalarFailure.Contract);
        Expect(failures, "Board", -1, -9);

        // Both the ordinal and doubling laws hold on a singleton zero.
        // Either expression is sound. Repeated builds must be stable.
        var singleton = Client.Replace(Stops, Column(1,0,1,1,1)).Replace(Bays, Column(0));
        foreach (var combined in new[] {
            new ProofModel([.. ordinal.Theorems, .. rates.Theorems]),
            new ProofModel([.. rates.Theorems, .. ordinal.Theorems]) })
        {
            var either = Apply(combined, singleton, "Bus");
            Pruned(either, bayBytes: 48);
            Expect(either, "Bus", 0, 0);
            Expect(either, "Bus", 1, -9);
        }

        // A wrapping evaluator would falsely recognize the second row.
        // Overflow evaluating the premise must decline the rewrite.
        var wrap = new GiveTheorems([predicates, new SourceText("""
            namespace Edge;
            import Give.Predicates;
            public theorem High(int[] a, int n) proves a[n] == n + 2147483647 {
                requires ForAll<int>(a, (int k) => a[k] == k + 2147483647);
                requires InBounds<int>(a, n);
                by Instantiate(0, n, 1);
                rewrite forward;
            }
            """, "Edge.gv")]).Model;
        var extremes = Apply(wrap, Redirect(2).Replace(Bays, Column(int.MaxValue,int.MinValue)), "Bus");
        Unchanged(extremes, "overflow in quantified predicate");
        Expect(extremes, "Bus", 0, int.MinValue);
        Expect(extremes, "Bus", 2, int.MaxValue);
        return checks;
    }
}
