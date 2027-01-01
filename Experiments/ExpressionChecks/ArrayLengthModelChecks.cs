// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

// Direct model checks, plus a source regression across the module version boundary.
internal static class ArrayLengthModelChecks
{
    private const int Max = 1_048_576 - 44;
    private const string Main = "Test.Run";
    private const string Child = "record.Child.n.int.payload.bytes@unit.Test";
    private const string Outer = "record.Reply.part.(Child.n.int.payload.bytes).again.int@unit.Test";

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Num(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Op(int id, string name, string type, params ImmutableArray<int> inputs) =>
        new(id, Form.Apply, name, type, inputs, [], []);
    private static Activity Pick(int id, string type, int test, int yes, int no) =>
        new(id, Form.Select, "Select", type, [test, yes, no], [], []);
    private static Plan Body(params ImmutableArray<Activity> steps) => Plan.Create(steps, steps.Length);
    private static EntryPackage Package(Plan plan, params NamedPlan[] more) =>
        new([new(Main, plan), .. more], [Main]);
    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);
    private static void Check(bool ok, string context)
    {
        if (!ok) throw new Exception("Array lengths: " + context);
    }

    private static void Reject(Action action, string context)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + context);
    }

    private static void Expect(Func<object> run, object expected, string context)
    {
        object actual;
        try { actual = run(); }
        catch (CompositionException e) when (e is { Entry: "Test.Read", Part: "Test.Part", Ordinal: 0, InnerException: { } cause }
            && ScalarRunner.Classify(cause) is { } inner) { actual = inner; }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { actual = fault; }
        Check(actual.Equals(expected), $"{context} expected {expected}, got {actual}");
    }

    private static EntryRunner Reload(EntryPackage package)
    {
        var bytes = package.Write();
        var loaded = EntryPackage.Read(bytes);
        Check(loaded.Write().SequenceEqual(bytes), "unstable package");
        return new(loaded.Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));
    }

    private static void Both(EntryRunner runner, object[] args, object expected, string context)
    {
        Expect(() => runner.RunChecked(args), expected, context + " checked");
        Expect(() => runner.Run(args), expected, context + " prepared");
    }

    private static ScalarComposition Compose(ScalarPlan scalar) =>
        ScalarComposition.Create([new("Test.Part", scalar)], [new("Test.Read", ["Test.Part"])]);

    private static void Counts()
    {
        int[] edges = [int.MinValue, -1, 0, 1, 2, Max - 1, Max, Max + 1, int.MaxValue];
        foreach (string name in new[] { "CountAppend", "CountReplace" })
        foreach (int operand in edges)
        {
            var plan = Body(Arg(1), Num(2, operand), Op(3, name, "int", 1, 2));
            var scalar = ScalarPlan.Read(Bytes(new ScalarPlan(plan).Write()));
            Check(scalar.UsesArrayLengths && scalar.Proof.UsesDynamicChecks && !scalar.Proof.Proven(scalar.Body, 3),
                "unjustified proof for " + name);
            var library = ScalarComposition.Read(Bytes(Compose(scalar).Write()));
            var wrapper = Body(Arg(1), Op(2, "scalar.Test.Read", "int", 1), Op(3, "FailureCode", "int", 2));
            var app = new EntryPackage([new(Main, wrapper)], [Main], library: library);
            Check(app.UsesArrayLengths && !wrapper.UsesArrayLengths, "library capability");
            var codes = Reload(app);
            var entry = Reload(Package(plan));
            var specialized = Reload(GiveSpecialization.Apply(Package(plan)));
            foreach (int length in edges)
            {
                object expected = name == "CountAppend"
                    ? length >= 0 && length < operand && operand <= Max ? length + 1 : InvalidValue
                    : length is < 0 or > Max ? InvalidValue : operand < 0 || operand >= length ? Bounds : length;
                string label = $"{name}({length},{operand})";
                Expect(() => ScalarRunner.RunChecked(scalar, length), expected, "scalar checked " + label);
                Expect(() => ScalarRunner.Run(scalar, length), expected, "scalar guided " + label);
                Expect(() => CompositionRunner.RunChecked(library, "Test.Read", length), expected, "composed checked " + label);
                Expect(() => CompositionRunner.Run(library, "Test.Read", length), expected, "composed guided " + label);
                Both(entry, [length], expected, label);
                Both(specialized, [length], expected, "specialized " + label);
                Both(codes, [length], expected switch { ScalarFailure.InvalidValue => 5, ScalarFailure.Bounds => 3, _ => 0 },
                    "failure code " + label);
            }
        }
    }

    private static void Control()
    {
        foreach (string name in new[] { "CountAppend", "CountReplace" })
        {
            foreach (var (first, second, expected) in new[] { (4, 5, DivisionByZero), (5, 4, Overflow), (2, 4, DivisionByZero) })
            {
                var plan = Body(Num(1, 0), Num(2, -1), Num(3, int.MinValue), Op(4, "Div", "int", 2, 1),
                    Op(5, "Div", "int", 3, 2), Op(6, name, "int", first, second));
                var scalar = ScalarPlan.Read(Bytes(new ScalarPlan(plan).Write()));
                Expect(() => ScalarRunner.RunChecked(scalar), expected, "strict checked " + name);
                Expect(() => ScalarRunner.Run(scalar), expected, "strict guided " + name);
                Both(Reload(Package(plan)), [], expected, name);
                Both(Reload(GiveSpecialization.Apply(Package(plan))), [], expected, "specialized " + name);
            }

            var branch = Body(Arg(1), Num(2, 0), Num(3, 7), Op(4, "Div", "int", 3, 2) with { Guards = [1] },
                Op(5, name, "int", 2, 2) with { Guards = [1], After = [4] }, Pick(6, "int", 1, 5, 3));
            var guarded = ScalarPlan.Read(Bytes(new ScalarPlan(branch).Write()));
            foreach (int flag in new[] { 0, 1 })
            {
                object expected = flag == 0 ? 7 : DivisionByZero;
                Expect(() => ScalarRunner.RunChecked(guarded, flag), expected, "guarded checked " + name);
                Expect(() => ScalarRunner.Run(guarded, flag), expected, "guarded guided " + name);
            }
            var package = Package(branch);
            foreach (var app in new[] { package, GiveSpecialization.Apply(package) })
            {
                var runner = Reload(app);
                Both(runner, [0], 7, "skipped " + name);
                Both(runner, [1], DivisionByZero, "prior failure " + name);
            }
        }
    }

    private static void Products()
    {
        // A leaf failure must stay dormant through a call, copy and branch.
        // Outer and child have different gates but share leaf offset zero.
        var ready = new NamedPlan("Test.Ready", Body(Arg(1, Outer), Op(2, "RecordReady", "int", 1)));
        Activity[] prefix = [
            Arg(1), Arg(2), Num(3, 0), Num(4, 1), Op(5, "Div", "int", 4, 3), Op(6, "Byte", "bytes", 5),
            Op(7, "Require", "int", 1, 4), Op(8, "CountReplace", "int", 4, 2),
            Op(9, "Record", Child, 5, 6) with { After = [8] },
            Op(10, "Record", Outer, 9, 5) with { After = [7] },
            Op(11, "Copy", Outer, 10), Op(12, "Field.0", Child, 11)
        ];
        void Cases(Activity last, object withoutOuter, object withoutChild, object constructed)
        {
            var app = Package(Body([.. prefix, last]), ready);
            foreach (var candidate in new[] { app, GiveSpecialization.Apply(app) })
            {
                var runner = Reload(candidate);
                Both(runner, [0, 2], withoutOuter, last.Name + " outer gate");
                Both(runner, [1, 2], withoutChild, last.Name + " child gate");
                Both(runner, [1, 0], constructed, last.Name + " field");
            }
        }
        Cases(Op(13, "call.Test.Ready", "int", 11), Contract, 1, 1);
        Cases(Op(13, "RecordReady", "int", 12), Contract, Bounds, 1);
        Cases(Op(13, "Field.0", "int", 12), Contract, Bounds, DivisionByZero);
        Cases(Op(13, "RecordReady", "int", 11) with { After = [11] }, Contract, Bounds, DivisionByZero);
        var selected = Package(Body([.. prefix, Op(13, "Record", Outer, 9, 5), Pick(14, Outer, 2, 11, 13),
            Op(15, "call.Test.Ready", "int", 14)]), ready);
        foreach (var candidate in new[] { selected, GiveSpecialization.Apply(selected) })
        {
            var runner = Reload(candidate);
            Both(runner, [0, 0], 1, "dormant bad constructor");
            Both(runner, [0, 1], Contract, "chosen bad constructor");
        }

        // Width 64 is the last exact mask. Wider records use the fallback.
        foreach (int width in new[] { 64, 65 })
        {
            string row = "record.Wide" + string.Concat(Enumerable.Range(0, width).Select(i => $".f{i}.int")) + "@unit.Test";
            var app = Package(Body(Arg(1), Num(2, 0), Op(3, "Div", "int", 1, 2),
                Op(4, "Require", "int", 1, 1), Op(5, "Record", row, [.. Enumerable.Repeat(3, width)]) with { After = [4] },
                Op(6, "RecordReady", "int", 5)));
            Check(app.Version == EntryPackage.LengthSchema, "wide product profile");
            var runner = Reload(app);
            Both(runner, [1], 1, "wide fields " + width);
            Both(runner, [0], Contract, "wide gate " + width);
        }
    }

    private static void Reads()
    {
        // Static authorization is independent of actual field demand.
        const string pair = "record.Pair.x.int.y.int@unit.Test";
        Activity Read(int id, string name) => Op(id, "host." + name, "int") with { Effect = Effect.Read };
        var plan = Body(Arg(1), Read(2, "First"), Read(3, "Second") with { After = [2] }, Read(4, "Lazy"),
            Op(5, "Record", pair, 4, 4) with { After = [2, 3] }, Op(6, "RecordReady", "int", 5),
            Op(7, "Field.0", "int", 5), Pick(8, "int", 1, 7, 6));
        var pkg = Package(plan);
        foreach (var original in new[] { pkg, GiveSpecialization.Apply(pkg) })
        {
            var app = EntryPackage.Read(original.Write());
            var grants = app.Analyze(Main).Requirements.Select(r => new HostBinding(r)).ToImmutableArray();
            Check(grants.Length == 3, "lost read contract");
            Reject(() => app.Link([Main], [.. grants.Where(g => g.Contract.Name != "host.Lazy")]), "missing lazy grant");
            var log = new List<string>();
            var runner = new EntryRunner(app.Link([Main], grants)[Main], (binding, _) =>
            {
                log.Add(binding.Contract.Name);
                return 17;
            });
            foreach (bool guided in new[] { false, true })
            foreach (int flag in new[] { 0, 1 })
            {
                log.Clear();
                object result = guided ? runner.Run([flag]) : runner.RunChecked([flag]);
                Check(result.Equals(flag == 0 ? 1 : 17) &&
                    log.SequenceEqual(flag == 0 ? ["host.First", "host.Second"] : new[] { "host.First", "host.Second", "host.Lazy" }),
                    "record demand " + string.Join(", ", log));
            }
        }
    }

    private static void Publication()
    {
        // The same constructor may be observed shallowly and published in
        // full. A successful readiness check cannot discharge publication.
        const string pair = "record.Pair.n.int.m.int@unit.Test";
        var make = Body(Arg(1), Num(2, 1), Op(3, "Div", "int", 2, 1), Op(4, "Record", pair, 2, 3));
        var count = Body(Arg(1), Op(2, "call.Test.Make", pair, 1), Op(3, "RecordReady", "int", 2),
            Num(4, 0), Op(5, "CountAppend", "int", 4, 3) with { After = [3] },
            Op(6, "CountReplace", "int", 5, 4));
        var app = new EntryPackage([new(Main, count), new("Test.Make", make)], [Main, "Test.Make"],
            null, null, [new("Test.Make", ["int"], pair)]);
        var json = Encoding.UTF8.GetString(app.Write());
        Mutate(json, "RecordReady", "CountAppend", b => EntryPackage.Read(b));
        Mutate(json, "give.entries.v17", "give.entries.v16", b => EntryPackage.Read(b));
        foreach (var source in new[] { app, GiveSpecialization.Apply(app) })
        {
            var pkg = EntryPackage.Read(source.Write());
            var links = pkg.Link(pkg.Exports, []);
            var runner = new EntryRunner(links["Test.Make"], (_, _) => throw new Exception("Unexpected host"));
            Both(Reload(pkg), [0], 1, "shallow shared constructor");
            Both(runner, [0], DivisionByZero, "published field");
            foreach (object value in new[] { runner.RunChecked([1]), runner.Run([1]) })
                Check(value is PublishedRecord record && record.Fields["m"].Equals(1), "published row");

            var link = links[Main];
            var wrong = Body(Arg(1), Op(2, "call.Test.Make", pair.Replace("@unit.Test", "@unit.Other"), 1),
                Op(3, "RecordReady", "int", 2));
            var forged = link with { Entry = link.Entry with { Plan = wrong, Slots = [], RequiredArguments = [] } };
            Reject(() => new EntryRunner(forged, (_, _) => throw new Exception("Unexpected host")), "substituted owner");
        }
    }

    private static void Mutate(string wire, string from, string to, Action<byte[]> read)
    {
        string edited = wire.Replace(from, to, StringComparison.Ordinal);
        Check(edited != wire, "missing mutation " + from);
        Reject(() => read(Bytes(edited)), from + " as " + to);
    }

    private static void Profiles()
    {
        var plain = Body(Arg(1));
        var direct = Body(Arg(1), Num(2, 3), Op(3, "CountAppend", "int", 1, 2));
        var part = new ScalarPlan(direct);
        var library = Compose(part);
        var linked = new EntryPackage([new(Main, plain)], [Main], library: library);
        var json = Encoding.UTF8.GetString(linked.Write());
        Check(part.Version == "give.scalar.v19" && library.Version == "give.composition.v13" &&
            linked.Version == "give.entries.v17" && EntryPackage.Read(linked.Write()).UsesArrayLengths,
            "unused linked capability");
        foreach (var (from, to) in new[] { ("give.entries.v17", "give.entries.v16"),
            ("give.composition.v13", "give.composition.v12"), ("give.scalar.v19", "give.scalar.v18"),
            ("monad.computation.v8", "monad.computation.v7"), ("CountAppend", "CountUnknown"),
            ("CountAppend", "RecordReady") })
            Mutate(json, from, to, b => EntryPackage.Read(b));

        var old = new ScalarPlan(plain);
        var oldApp = Package(plain);
        Check(old.Version == "give.scalar.v1" && Compose(old).Version == "give.composition.v1" &&
            oldApp.Version == "give.entries.v1", "changed ordinary wire");
        Mutate(old.Write(), old.Version, ScalarPlan.LengthSchema, b => ScalarPlan.Read(b));
        Mutate(Compose(old).Write(), Compose(old).Version, ScalarComposition.LengthSchema, b => ScalarComposition.Read(b));
        Mutate(Encoding.UTF8.GetString(oldApp.Write()), oldApp.Version, EntryPackage.LengthSchema, b => EntryPackage.Read(b));
        Mutate(PlanDocument.Write([new("Old", plain)]), "monad.computation.v1", "monad.computation.v8", b => PlanDocument.Read(b));

        var step = Body(Arg(1), Arg(2), Op(3, "CountReplace", "int", 1, 2));
        var main = Plan.Create([Arg(1), Num(2, 0), Op(3, "Fold.Step", "int", 2, 1)], 1);
        var hidden = ScalarPlan.Read(Bytes(new ScalarPlan(main, [new("Step", step)]).Write()));
        Check(!main.UsesArrayLengths && hidden.Version == ScalarPlan.LengthSchema &&
            hidden.Functions["Step"].UsesArrayLengths, "dormant step");
        var added = new EntryPackage([new(Main, plain), new("Test.Extra", step)], [Main], oldApp);
        var removed = new EntryPackage([new(Main, plain)], [Main], added);
        Check(EntryPackage.Read(added.Write()).UsesArrayLengths && !removed.UsesArrayLengths &&
            removed.Write().SequenceEqual(oldApp.Write()), "stale incremental profile");

        var dormant = Package(Body(Arg(1), Num(2, 0), Op(3, "CountReplace", "int", 2, 1),
            Pick(4, "int", 2, 3, 1)));
        var compact = GiveSpecialization.Apply(EntryPackage.Read(dormant.Write()));
        Check(dormant.UsesArrayLengths && !compact.UsesArrayLengths, "dead operation survived compaction");
        Both(Reload(compact), [8], 8, "compacted branch");
    }

    private static void Signatures()
    {
        const string row = "record.Row.x.int.y.int@unit.Test";
        var ready = Body(Arg(1), Op(2, "Record", row, 1, 1), Op(3, "RecordReady", "int", 2));
        Check(ready.UsesArrayLengths && Package(ready).Version == EntryPackage.LengthSchema, "ready-only profile");
        Both(Reload(Package(ready)), [7], 1, "ready-only");
        Reject(() => new ScalarPlan(ready), "retained operation in scalar");
        foreach (string name in new[] { "CountAppend", "CountReplace" })
        {
            var invalid = Plan.Create([Arg(1), Op(2, "Widen", "long", 1), Op(3, name, "int", 1, 2)], 1);
            Reject(() => new ScalarPlan(invalid), "unused ill-typed scalar " + name);
        }
        foreach (var bad in new[] { Op(4, "RecordReady", "int", 1), Op(4, "RecordReady", "int", 3, 3),
            Op(4, "RecordReady", "long", 3), Op(4, "RecordReady", "int", 3) with { Effect = Effect.Read },
            Op(4, "CountAppend", "int", 1), Op(4, "CountAppend", "int", 1, 2),
            Op(4, "CountReplace", "int", 2, 1), Op(4, "CountReplace", "int", 1, 3),
            Op(4, "CountAppend", "long", 1, 1), Op(4, "CountReplace", "int", 1, 1) with { Effect = Effect.Read } })
        {
            var wrong = Plan.Create([Arg(1), Op(2, "Widen", "long", 1), Op(3, "Record", row, 1, 1), bad], 1);
            Check(!wrong.UsesArrayLengths, "retagged wrong signature " + bad.Name);
            Reject(() => Package(Body(Arg(1)), new NamedPlan("Test.Private", wrong)), "dormant " + bad.Name);
        }

        // SHA-256 of each generic document on the pre-length model.
        foreach (var (name, pin) in new[] {
            ("CountAppend", "10a4406fd5962d1105266479f42b71cbc0ff172dbab10de57f7cb2925a5c8a4b"),
            ("CountReplace", "9dca2f25e16ceb2b97ba220309b5d33e39cba3e09bf417d632db3a4353000718"),
            ("RecordReady", "0256d32a5e9a53c837ee764adabb854eff1cb0ba12bb764d0cab5485c16913ee") })
        {
            var plan = name == "RecordReady" ? ready : Body(Arg(1), Op(2, name, "int", 1, 1));
            var typed = PlanDocument.Write([new("External", plan)]);
            var historical = PlanDocument.WriteGeneric([new("External", plan)]);
            Check(Convert.ToHexStringLower(SHA256.HashData(Bytes(historical))) == pin, "generic bytes " + name);
            var generic = PlanDocument.ReadGeneric(Bytes(historical));
            Check(!generic[0].Plan.UsesArrayLengths && PlanDocument.WriteGeneric(generic) == historical &&
                historical.Replace("monad.computation.v1", "monad.computation.v8") == typed &&
                PlanDocument.Read(Bytes(typed))[0].Plan.UsesArrayLengths, "generic contract " + name);
            Reject(() => PlanDocument.Read(Bytes(historical)), "generic as typed " + name);
            Reject(() => PlanDocument.ReadGeneric(Bytes(typed)), "typed as generic " + name);
            Reject(() => PlanDocument.Write(generic), "implicit interpretation " + name);
            Reject(() => new ScalarPlan(generic[0].Plan), "generic scalar " + name);
            Reject(() => Package(generic[0].Plan), "generic entry " + name);

            var id = Body(Arg(1));
            var library = ScalarComposition.Create([new(name, new(id))], [new(name, [name])]);
            var call = Body(Arg(1), Op(2, "call.Test." + name, "int", 1), Op(3, "scalar." + name, "int", 2));
            var legacy = new EntryPackage([new(Main, call), new("Test." + name, id)], [Main], library: library);
            Check(!legacy.UsesArrayLengths && legacy.Version == "give.entries.v2", "user name " + name);
            Both(Reload(legacy), [42], 42, "ordinary call " + name);
        }
    }

    private static void SourceDemand()
    {
        var library = new SourceText("""
            namespace Lib;
            private record Row { int key; int spare; requires Valid; }
            private bool Valid(int key, int spare) { return key > 0; }
            private record Single { int value; }
            public int Inspect(int n) {
                if (n == 2) { return Count(Append(Single[](), Single(1/0))); }
                var a = Append(Row[](), Row(2, 1/0));
                if (n == 0) { return a[1].spare; }
                if (n == 1) { return Append(a, Row(0, 4))[0].spare; }
                return a[0].spare;
            }
            """.ReplaceLineEndings("\n"), "Lib.gv");
        var client = new SourceText("namespace Test; import Lib; public int Run(int n){return Inspect(n);}", "Test.gv");
        var source = new GivePackage([client, library], entries: [Main]).Model;
        var wire = GiveModule.Create("Lib", [library]).Write();
        EntryPackage Link(GiveModule module) => new GivePackage([client], modules: [module], entries: [Main]).Model;
        var fresh = Link(GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire))));
        foreach (var package in new[] { source, fresh, GiveSpecialization.Apply(fresh) })
        {
            var runner = Reload(package);
            Both(runner, [0], Bounds, "index before spare");
            Both(runner, [1], Contract, "invalid append before spare");
            Both(runner, [2], 1, "one-field length");
            Both(runner, [3], DivisionByZero, "demanded spare");
        }

        // Reconstruct the concrete v14 module. Both byte pins and all four
        // observations were recorded on signed b100aeb before independent lengths.
        var bytes = Bytes(Encoding.UTF8.GetString(wire).Replace("give.module.v21", "give.module.v14", StringComparison.Ordinal));
        var old = Link(GiveModule.Read(bytes, "00f156437d3b1c72e075ba9170d06be7ef7b3ed8e217fb3f966cfab63f5b78b2"));
        Check(Convert.ToHexStringLower(SHA256.HashData(old.Write())) ==
            "a52e645ef7fc987b6734c2c541359adcc8140909f5d3fbe234413270745ad889", "changed v14 linking");
        var previous = Reload(old);
        foreach (int n in new[] { 0, 1, 2, 3 })
            Both(previous, [n], DivisionByZero, "v14 payload " + n);
    }

    public static void Run()
    {
        Counts();
        Control();
        Products();
        Reads();
        Publication();
        Profiles();
        Signatures();
        SourceDemand();
        Console.WriteLine("PASS independent array lengths, record demand and exact model profiles");
    }
}
