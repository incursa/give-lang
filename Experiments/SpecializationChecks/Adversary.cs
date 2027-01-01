// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class Adversary
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    // Generate ordinary source. No collection library or dictionary names.
    private static string Samples(int start, int count) => Enumerable.Range(start, count)
        .Aggregate("int[]()", (a, x) => $"Append({a},{x.ToString(CultureInfo.InvariantCulture)})");

    private static EntryPackage Compile(params string[] exports)
    {
        const string atlas = """
            namespace Lab; public const int Datum=10;
            """;
        string client = $$"""
            namespace Reader; import Lab;
            private record Scale { int[] marks; int[] drift; int[] archive; int origin; }
            private const Scale Fixed=Scale({{Samples(50,4)}},{{Samples(33,6)}},{{Samples(91200,32)}},Datum);
            private const Scale Irregular=Scale(int[](),{{Samples(71,6)}},{{Samples(81200,32)}},20);
            private int Scan(Scale s,int k){
                var total=0;
                for(var i=0;i<Count(s.drift);i++){
                    if(i<k){total=total+s.drift[i];}
                }
                return total;
            }
            private int Read(Scale s,int k){
                if(Count(s.marks)>0){
                    if(k<s.origin){return -1;}
                    return s.marks[k-s.origin];
                }
                return Scan(s,k);
            }
            public int Direct(int k){return Read(Fixed,k);}
            public int Imported(int k){return Read(Fixed,k+Datum);}
            public int Total(int k){return Read(Irregular,k);}
            private record Seal { int[] band; int ticket; requires Valid; }
            private bool Valid(int[] band,int ticket){return Count(band)>0 && ticket>0;}
            private int Extract(Seal s,int i){return s.band[i];}
            public int Validate(int k){return Extract(Seal(Fixed.marks,k),k-1);}
            public int Alternate(int k){
                if(k<0){return Read(Irregular,0-k);}
                return Read(Fixed,k);
            }
            """;
        const string eventsSource = """
            namespace Events;
            import Reader;
            read int Meter(int k);
            ordered journal int Stamp(int k);
            private record Rule { int bias; int ticket; requires Active; }
            private bool Active(int bias,int ticket){return ticket>0;}
            private const Rule Primary=Rule(10,1);
            private const Rule Secondary=Rule(0,2);
            private int Pick(Rule s,int i,int spare){
                if(s.bias>0){return Direct(i);}
                return spare;
            }
            public int Live(int k){return Pick(Rule(10,Meter(k)),k,1/0);}
            public int Lazy(int k){return Pick(Primary,k,Meter(k)+1/(k-11));}
            public int Force(int k){return Pick(Secondary,k,Meter(k)+1/(k-11));}
            public int Log(int k) requires (k!=0) {
                var x=Stamp(k);
                var y=Stamp(100/(k-11));
                var m=Meter(k);
                return Direct(k)+m+m;
            }
            public int First(int k){return (8/k)+Direct(k+20);}
            """;
        return new GivePackage([new(client, "Reader.gv"), new(atlas, "Lab.gv"), new(eventsSource, "Events.gv")],
            entries: [.. exports]).Model;
    }

    private static ByteConstant Column(int first, int size)
    {
        var data = OwnedColumn.Empty("int");
        foreach (int x in Enumerable.Range(first, size)) data = OwnedColumn.Append("int", data, x);
        return new(data);
    }

    private static EntryPackage Change(EntryPackage original, ByteConstant old, ByteConstant replacement)
    {
        int edits = 0;
        Activity Edit(Activity a)
        {
            if (!old.Equals(a.Bytes)) return a;
            edits++;
            return a with { Bytes = replacement };
        }
        var result = new EntryPackage([.. original.Definitions.Select(d => new NamedPlan(d.Name,
            Plan.Create([.. d.Plan.Steps.Select(s => Edit(s.Activity))], d.Plan.Result)))], original.Exports);
        Check(edits == 1, "expected one independent literal");
        return result;
    }

    private static Activity[] Activities(EntryPackage p) =>
        [.. p.Definitions.SelectMany(d => d.Plan.Steps.Select(s => s.Activity))];

    private static string Size(EntryPackage p) =>
        $"{p.Definitions.Length} bodies, {Activities(p).Length} activities, {p.ConstantBytes} literal bytes, {p.Write().Length} wire bytes";

    private static EntryPackage Replay(byte[] bytes)
    {
        var p = EntryPackage.Read(bytes);
        Check(p.Write().SequenceEqual(bytes), "unstable retained package");
        return p;
    }

    private sealed record Observation(object Result, string Effects, IterationEvent[] Iterations);

    private static Observation Observe(LinkedEntry root, bool guided, int input, int limit)
    {
        List<IterationEvent> iterations = [];
        List<string> effects = [];
        var runner = new EntryRunner(root, (binding, args) =>
        {
            var n = (int)args.Single();
            effects.Add(FormattableString.Invariant($"{binding.Contract.Name}({n})"));
            return n;
        });
        var options = new IterationOptions(limit, iterations.Add);
        object result;
        try
        {
            result = guided ? runner.Run([input], default, options) : runner.RunChecked([input], default, options);
        }
        catch (IterationLimitException ex) when (ex.Limit == limit) { result = typeof(IterationLimitException); }
        catch (Exception ex) when (ScalarRunner.Classify(ex) is { } failure) { result = failure; }
        return new(result, string.Join(",", effects), [.. iterations]);
    }

    private sealed class Audit
    {
        public EntryPackage Before { get; }
        public EntryPackage After { get; }
        private readonly IReadOnlyDictionary<string, LinkedEntry>[] runs;
        public int Checks { get; private set; }

        public Audit(string label, EntryPackage model)
        {
            var bytes = model.Write();
            Before = Replay(bytes);
            var optimized = GiveSpecialization.Apply(Before);
            After = Replay(optimized.Write());
            Check(Before.Write().SequenceEqual(bytes), "optimization modified its input");
            Check(GiveSpecialization.Apply(Replay(bytes)).Write().SequenceEqual(After.Write()), "unstable specialization");
            Check(GiveSpecialization.Apply(After).Write().SequenceEqual(After.Write()), "specialization did not converge");
            Check(Before.Exports.SequenceEqual(After.Exports), "exports changed");
            Console.WriteLine($"Adversary {label} {Size(Before)} -> {Size(After)}");

            // Supply a fixed allowlist independently of inferred requirements.
            HostBinding meter = new(new("host.Events.Meter", ["int"], "int", Effect.Read));
            HostBinding stamp = new(new("host.Events.Stamp", ["int"], "int", Effect.Ordered, "journal"), "journal-state");
            runs = [Before.Link(Before.Exports, [meter, stamp]), After.Link(After.Exports, [meter, stamp])];
            foreach (var name in Before.Exports)
            {
                var a = runs[0][name];
                var b = runs[1][name];
                Check(a.Entry.Inputs is ["int"] && b.Entry.Inputs is ["int"] &&
                    a.Entry.Output == "int" && b.Entry.Output == "int" &&
                    a.Bindings.Keys.ToHashSet().SetEquals(b.Bindings.Keys), name + " changed entry contract");
            }
        }

        public void Expect(string name, int input, object expected, int? visits = null, int limit = 0, string effects = "")
        {
            IterationEvent[]? baseline = null;
            foreach (var linked in runs)
            foreach (bool guided in new[] { false, true })
            {
                var actual = Observe(linked[name], guided, input, limit);
                baseline ??= actual.Iterations;
                // Null means the loop is dormant. Zero still requires open and close.
                bool trace = visits is int n
                    ? actual.Iterations.Length == n + 2 && actual.Iterations[0].Phase == IterationPhase.Open &&
                        actual.Iterations[^1] is { Phase: IterationPhase.Close } last && last.Visits == n &&
                        actual.Iterations.Count(e => e.Phase == IterationPhase.Visit) == n
                    : actual.Iterations.Length == 0;
                Check(expected.Equals(actual.Result) && effects == actual.Effects && trace &&
                    baseline.SequenceEqual(actual.Iterations),
                    $"{name}({input}) guided={guided} optimized={ReferenceEquals(linked, runs[1])} " +
                    $"expected {expected}, {effects}, {visits} visits, observed {actual.Result}, " +
                    $"{actual.Effects}, {string.Join(", ", actual.Iterations.AsEnumerable())}");
                Checks++;
            }
        }
    }

    public static int Run()
    {
        const string direct = "Reader.Direct";
        var model = Compile(direct);
        var dense = new Audit("direct", model);
        var marks = Column(50, 4);
        var drift = Column(33, 6);
        var archive = Column(91200, 32);
        var prior = Activities(dense.Before);
        var kept = Activities(dense.After);
        var discarded = drift.Length + archive.Length;
        Check(prior.Any(a => drift.Equals(a.Bytes)) && prior.Any(a => archive.Equals(a.Bytes)) &&
            prior.Any(a => marks.Equals(a.Bytes)) && prior.Any(a => a.Name.StartsWith("Iterate.", StringComparison.Ordinal)),
            "missing source controls");
        Check(kept.Any(a => marks.Equals(a.Bytes)) && kept.All(a => !drift.Equals(a.Bytes) && !archive.Equals(a.Bytes)) &&
            dense.Before.ConstantBytes - dense.After.ConstantBytes >= discarded &&
            dense.After.Write().Length < dense.Before.Write().Length, "unused literal storage survived");
        Check(kept.Length < prior.Length && dense.After.Definitions.Length < dense.Before.Definitions.Length &&
            dense.After.Definitions.All(d => d.Name != "Reader.Scan") &&
            kept.All(a => !a.Name.StartsWith("Iterate.", StringComparison.Ordinal)), "retained cold loop or no reduction");
        dense.Expect(direct, int.MinValue, -1);
        for (int i = 0; i < 4; i++) dense.Expect(direct, 10 + i, 50 + i);
        dense.Expect(direct, 14, ScalarFailure.Bounds);
        dense.Expect(direct, int.MaxValue, ScalarFailure.Bounds);

        var mixed = new Audit("shared", Compile(direct, "Reader.Total", "Reader.Alternate", "Reader.Imported", "Reader.Validate"));
        mixed.Expect(direct, 12, 52);
        mixed.Expect("Reader.Imported", 3, 53);
        mixed.Expect("Reader.Imported", int.MaxValue, ScalarFailure.Overflow);
        mixed.Expect("Reader.Total", 12, 441, 6, 6);
        mixed.Expect("Reader.Total", 0, 0, 6, 6);
        mixed.Expect("Reader.Total", 2, typeof(IterationLimitException), 5, 5);
        mixed.Expect("Reader.Alternate", 10, 50);
        mixed.Expect("Reader.Alternate", -3, 216, 6, 6);
        // The first visit demands the negation. A zero quota must win over overflow.
        mixed.Expect("Reader.Alternate", int.MinValue, typeof(IterationLimitException), 0);
        mixed.Expect("Reader.Alternate", int.MinValue, ScalarFailure.Overflow, 1, 6);
        mixed.Expect("Reader.Validate", int.MinValue, ScalarFailure.Contract);
        mixed.Expect("Reader.Validate", 0, ScalarFailure.Contract);
        mixed.Expect("Reader.Validate", 3, 52);
        mixed.Expect("Reader.Validate", 5, ScalarFailure.Bounds);

        var host = new Audit("effects", Compile("Events.Live", "Events.Lazy", "Events.Force", "Events.Log", "Events.First"));
        // A known bias cannot bypass the validator on the other field.
        host.Expect("Events.Live", -1, ScalarFailure.Contract, effects: "host.Events.Meter(-1)");
        host.Expect("Events.Live", 11, 51, effects: "host.Events.Meter(11)");
        host.Expect("Events.Live", 14, ScalarFailure.Bounds, effects: "host.Events.Meter(14)");
        host.Expect("Events.Lazy", 11, 51);
        host.Expect("Events.Lazy", 14, ScalarFailure.Bounds);
        host.Expect("Events.Force", 11, ScalarFailure.DivisionByZero, effects: "host.Events.Meter(11)");
        host.Expect("Events.Force", 12, 13, effects: "host.Events.Meter(12)");
        host.Expect("Events.Log", 0, ScalarFailure.Contract);
        host.Expect("Events.Log", 11, ScalarFailure.DivisionByZero, effects: "host.Events.Meter(11),host.Events.Stamp(11)");
        host.Expect("Events.Log", 12, 76, effects: "host.Events.Meter(12),host.Events.Stamp(12),host.Events.Stamp(100)");
        host.Expect("Events.Log", 14, ScalarFailure.Bounds, effects: "host.Events.Meter(14),host.Events.Stamp(14),host.Events.Stamp(33)");
        host.Expect("Events.First", 0, ScalarFailure.DivisionByZero);
        host.Expect("Events.First", int.MaxValue, ScalarFailure.Overflow);

        // Keep entry names identical. A new literal can reverse reachability or fail on demand.
        var changed = new Audit("changed", Change(model, marks, Column(67, 4)));
        changed.Expect(direct, 12, 69);
        var empty = new Audit("empty", Change(model, marks, Column(0, 0)));
        empty.Expect(direct, 12, 213, 6, 6);
        empty.Expect(direct, 12, typeof(IterationLimitException), 0);
        var damaged = new Audit("damaged", Change(model, marks, new([.. marks.ToArray(), 0])));
        damaged.Expect(direct, int.MinValue, ScalarFailure.InvalidValue);
        damaged.Expect(direct, 12, ScalarFailure.InvalidValue);
        var badHeader = marks.ToArray();
        badHeader[0] ^= 1;
        var malformed = new Audit("same size, bad tag", Change(model, marks, new(badHeader)));
        malformed.Expect(direct, 9, ScalarFailure.InvalidValue);
        var dormant = new Audit("dormant", Change(model, drift, new([.. drift.ToArray(), 0])));
        dormant.Expect(direct, 12, 52);
        dormant.Expect(direct, 14, ScalarFailure.Bounds);

        // The same helper has a constant caller and a second caller inside
        // an iteration step. The loop index must contribute to the join.
        const string steps = """
            namespace Probe;
            private int Read(int x){if(x==0){return 1;} return 9;}
            public int Main(int n){
                var v=Read(0);
                for(var i=0;i<n;i++){v=v+Read(i);}
                return v;
            }
            private int Rate(int x){if(x==0){return 3;} return 10/(1-x);}
            private int Forward(int x){return Rate(x);}
            public int Charge(int n){
                var v=Rate(0);
                for(var i=0;i<n;i++){v=v+Forward(i);}
                return v;
            }
            """;
        var loop = new Audit("loop caller", new GivePackage([new(steps, "Probe.gv")]).Model);
        loop.Expect("Probe.Main", 0, 1, 0);
        loop.Expect("Probe.Main", 3, 20, 3, 3);
        loop.Expect("Probe.Charge", 1, 6, 1, 1);
        loop.Expect("Probe.Charge", 2, typeof(IterationLimitException), 1, 1);
        loop.Expect("Probe.Charge", 2, ScalarFailure.DivisionByZero, 2, 2);
        return dense.Checks + mixed.Checks + host.Checks + changed.Checks + empty.Checks + damaged.Checks +
            malformed.Checks + dormant.Checks + loop.Checks;
    }
}
