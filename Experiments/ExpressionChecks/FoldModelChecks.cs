// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Computation;

// Model admission only. Build the graphs by hand, independently of source
// lowering, specialization, the chosen scheduler and any provider.
internal static class FoldModelChecks
{
    private const string Root = "Unit.Main";
    private const string Step = "Unit.Step";
    private const string Fold = "Fold." + Step;
    private const string V18 = "give.entries.v18";

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Num(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Op(int id, string op, string type, params ImmutableArray<int> inputs) =>
        new(id, Form.Apply, op, type, inputs, [], []);
    private static Plan Body(params ImmutableArray<Activity> nodes) => Plan.Create(nodes, nodes.Length);
    private static Plan Sum() => Body(Arg(1), Arg(2), Op(3, "Add", "int", 1, 2));
    private static Plan Site(string op = Fold, string state = "int", string source = "int") =>
        Body(Arg(1, source), Arg(2, state), Op(3, op, state, 1, 2));
    private static EntryPackage Package(Plan root, Plan step, params ImmutableArray<NamedPlan> more) =>
        new([new(Root, root), new(Step, step), .. more], [Root]);

    private static void Check(bool valid, string context)
    {
        if (!valid) throw new Exception("Fold model failed for " + context);
    }

    private static void Reject(Action create, string context)
    {
        try { create(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + context);
    }

    private static EntryPackage Reload(EntryPackage package, string version = V18, string? pin = null)
    {
        var wire = package.Write();
        if (pin != null) Check(Convert.ToHexStringLower(SHA256.HashData(wire)) == pin, "legacy bytes " + version);
        var loaded = EntryPackage.Read(wire);
        Check(loaded.Version == version && loaded.OperationsVersion == version &&
            loaded.UsesRetainedFolds == (version == V18) && wire.SequenceEqual(loaded.Write()), version);
        return loaded;
    }

    private static void Edit(EntryPackage package, string from, string to)
    {
        string original = Encoding.UTF8.GetString(package.Write());
        string edited = original.Replace(from, to, StringComparison.Ordinal);
        Check(edited != original, "missing edit " + from);
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(edited)), from + " to " + to);
    }

    private static void Profiles()
    {
        Check(EntryPackage.FoldSchema == V18 && EntryPackage.IsSupportedSchema(V18), "reader");
        foreach (string type in new[] { "int", "long", "text", "bytes", "bool", "char", "ushort" })
        foreach (bool bytes in new[] { false, true })
        {
            string op = bytes ? "FoldBytes." + Step : Fold;
            var step = Body(Arg(1, type), Arg(2), Op(3, "Copy", type, 1));
            var model = Reload(Package(Site(op, type, bytes ? "bytes" : "int"), step));
            var root = model.Analyze(Root);
            Check(root.Dependencies is [{ Name: Step }] && root.RequiredArguments is [0, 1] &&
                root.Requirements.IsEmpty && EntryRegistry.DefinitionTarget(op) == Step, type);
        }

        var sum = Reload(Package(Site(), Sum()));
        Edit(sum, Fold, "FoldBytes." + Step);
        Edit(sum, Fold, "Fold.Unit.Missing");
        Edit(sum, Fold, "call." + Step);
        Edit(sum, Fold, "Fold.Step");
        Edit(sum, Fold, "Fold.Unit.Main");
        Edit(sum, "Add", "host.Unit.Hidden");
        foreach (string version in Enumerable.Range(1, 17).Select(n => "give.entries.v" + n)
            .Append(EntryPackage.WideSchema))
            Edit(sum, V18, version);

        // Unexported bodies still determine the minimum reader.
        Reload(new([new(Root, Body(Arg(1))), new("Unit.Dormant", Site()), new(Step, Sum())], [Root]));
        var ordinary = Body(Arg(1), Arg(2), Op(3, "call.Unit.Fold", "int", 1, 2),
            Op(4, "call.Unit.FoldBytes", "int", 3, 2));
        var old = Reload(new([new(Root, ordinary), new("Unit.Fold", Sum()), new("Unit.FoldBytes", Sum())], [Root]),
            "give.entries.v1", "678885027f620320538d35d845ba53d687283da46aad8bfba94e05332aac042e");
        Edit(old, old.Version, V18);
        var count = Reload(new([new(Root, Site("CountReplace"))], [Root]), "give.entries.v17",
            "6ba61b6929fc98abdcd24a9d421eef8b1e9f18085ae2c32b41c64f1b09b7deaf");
        Edit(count, count.Version, V18);
        Reload(new([.. sum.Definitions, new("Unit.Revise", Site("CountReplace"))], [Root]));
    }

    private static void Signatures()
    {
        Reject(() => Package(Site(source: "bytes"), Sum()), "byte count");
        Reject(() => Package(Site("FoldBytes." + Step), Sum()), "integer bytes");
        Reject(() => Package(Site(state: "long"), Sum()), "wrong seed");
        Reject(() => Package(Body(Arg(1), Arg(2), Op(3, Fold, "long", 1, 2)), Sum()), "wrong result");
        Reject(() => Package(Body(Arg(1), Op(2, Fold, "int", 1)), Sum()), "missing seed");
        Reject(() => Package(Body(Arg(1), Arg(2), Op(3, Fold, "int", 1, 2, 1)), Sum()), "extra operand");
        foreach (string type in new[] { "lines", "view" })
            Reject(() => Package(Site(state: type), Body(Arg(1, type), Arg(2), Op(3, "Copy", type, 1))), type);
        foreach (var invalid in new[] { Body(Arg(1)), Body(Arg(1), Arg(2), Arg(3)),
            Body(Arg(1, "long"), Arg(2)), Body(Arg(1), Arg(2, "char"), Num(3, 1)),
            Body(Arg(1), Arg(2), Op(3, "Truth", "bool", 2)), Site("call." + Root) })
            Reject(() => Package(Site(), invalid), "step signature or cycle");
        var fold = Op(3, Fold, "int", 1, 2);
        foreach (var bad in new[] { fold with { Effect = Effect.Read },
            fold with { Effect = Effect.Ordered, Resource = "ledger", Groups = ["journal"] } })
            Reject(() => Package(Body(Arg(1), Arg(2), bad), Sum()), "effectful fold");
    }

    private static void Products()
    {
        static string Row(int width) => "record.Row" +
            string.Concat(Enumerable.Range(0, width).Select(i => $".f{i}.int")) + "@unit.Unit";
        static EntryPackage Product(string row, string? stepPort = null)
        {
            var fields = RecordLayout.Ports(row).First().Layout.Fields;
            var seed = Op(3, "Record", row, [.. fields.Select(f => f.Type == "lines" ? 2 : 1)]);
            var body = Body(Arg(1), Arg(2, "lines"), seed, Op(4, Fold, row, 1, 3));
            var step = Body(Arg(1, stepPort ?? row), Arg(2), Op(3, "Copy", stepPort ?? row, 1));
            return new([new(Root, body), new(Step, step)], [Root], null, null,
                [new(Root, ["int", "lines"], row)]);
        }
        Reload(Product(Row(1)));
        Reload(Product(Row(64)));
        var line = Reload(Product("record.Log.n.int.events.lines@unit.Unit"));
        Check(line.RecordResults.Count == 1 && line.Analyze(Root).RequiredArguments is [0, 1], "line leaf");
        Edit(line, "@unit.Unit", "@unit.Other");
        Reject(() => Product(Row(65)), "65 leaves");
        Reject(() => Product(Row(2), Row(2).Replace("@unit.Unit", "@unit.Other")), "foreign seed");
        const string nested = "record.Outer.part.(Inner.n.int)@unit.Unit";
        var inner = Op(2, "Record", "record.Inner.n.int@unit.Unit", 1);
        var root = Body(Arg(1), inner, Op(3, "Record", nested, 2), Op(4, Fold, nested, 1, 3),
            Op(5, "RecordReady", "int", 4));
        Reject(() => Package(root, Body(Arg(1, nested), Arg(2), Op(3, "Copy", nested, 1))), "nested row");

        // Projecting only f0 still requires the entire initial state.
        var projected = Body(Arg(1), Arg(2), Arg(3), Op(4, "Record", Row(2), 2, 3),
            Op(5, Fold, Row(2), 1, 4), Op(6, "Field.0", "int", 5));
        var model = Reload(Package(projected, Body(Arg(1, Row(2)), Arg(2), Op(3, "Record", Row(2), 2, 2))));
        Check(model.Analyze(Root).RequiredArguments is [0, 1, 2], "projected seed");
    }

    private static Plan Hidden(string op) => Body(Arg(1), Arg(2), Num(3, 0),
        Op(4, op, "int", 1, 2) with { Guards = [3] }, Op(5, "Copy", "int", 1));

    private static void Closure()
    {
        var root = Site();
        var step = Site("call.Aux.Next");
        var original = Reload(Package(root, step, new NamedPlan("Aux.Next", Sum())));
        var link = original.Link([Root], [])[Root];
        Check(link.Entry.Dependencies.Length == 2, "transitive helper");
        var edited = new NamedPlan("Aux.Next", Hidden("host.Aux.Pure"));
        var changed = original.Definitions.Replace(original.Definitions.Single(d => d.Name == edited.Name), edited);
        Reject(() => new EntryPackage(changed, [Root], original), "stale transitive grant");
        var forged = link with { Entry = link.Entry with { Dependencies = [.. link.Entry.Dependencies
            .Select(d => d.Name == edited.Name ? d with { Plan = edited.Plan } : d)] } };
        Reject(() => EntryRegistry.Revalidate(forged, out _), "forged summary");
        Reject(() => Package(root, Hidden("host.Unit.Pure")), "dormant pure host");

        var loop = Body(Arg(1), Arg(2), Op(3, "Truth", "bool", 2),
            Op(4, "IterationResult", "iteration.int", 3, 1));
        foreach (string op in new[] { "Fold.Aux.Sum", "Iterate.Aux.Loop" })
        {
            NamedPlan target = op.StartsWith("Fold.", StringComparison.Ordinal)
                ? new("Aux.Sum", Sum()) : new("Aux.Loop", loop);
            var helper = new NamedPlan("Aux.Next", Hidden(op));
            Reload(new([new(Root, root), new(Step, Sum()), helper, target], [Root]));
            Reject(() => Package(root, step, helper, target), "transitive " + op);
        }
    }

    private static void Linked()
    {
        var fold = new ScalarPlan(Body(Arg(1), Num(2, 0), Op(3, "Fold.Step", "int", 1, 2)), [new("Step", Sum())]);
        var legacy = new ScalarPart("Legacy.Sum", fold);
        var path = new ScalarEntry("Legacy.Path", [legacy.Name]);
        var linked = ScalarComposition.Create([legacy], [path]);
        Reload(new([new(Root, Body(Arg(1), Op(2, "scalar.Legacy.Path", "int", 1)))], [Root], library: linked),
            "give.entries.v2", "c55956a05eb1002bfe886fb8aeac320075ae1b9ccfc0dd8b7de62acd281528be");

        // This port really exists in the library. Even a matching signature
        // and a pinned single-leaf layout cannot make it a local state.
        const string row = "record.Row.f0.int";
        var pin = new string('a', 64);
        string port = row + "@" + pin;
        var make = new ScalarPlan(Body(Arg(1), Op(2, "PublishRecord", row, 1)));
        var pinned = ScalarComposition.Create([new("Legacy.Make", make, OutputModule: pin)],
            [new("Legacy.Export", ["Legacy.Make"])]);
        var seed = Op(2, "scalar.Legacy.Export", port, 1);
        var step = new NamedPlan(Step, Body(Arg(1, port), Arg(2), Op(3, "Copy", port, 1)));
        Plan Use(string op) => Body(Arg(1), seed, Op(3, op, port, op == Fold ? [1, 2] : [2, 1]),
            Op(4, "Field.0", "int", 3));
        Reload(new([new(Root, Use("call." + Step)), step], [Root], library: pinned), "give.entries.v2");
        Reject(() => new EntryPackage([new(Root, Use(Fold)), step], [Root], library: pinned), "pinned state");

        var loop = new ScalarPlan(Body(Arg(1), Num(2, 0), Op(3, "Iterate.Step", "int", 1, 2)),
            [new("Step", Body(Arg(1), Arg(2), Op(3, "Truth", "bool", 2),
                Op(4, "IterationResult", "iteration.int", 3, 1)))]);
        var plain = new ScalarPart("Legacy.Id", new ScalarPlan(Body(Arg(1))));
        var helper = Body(Arg(1), Arg(2), Num(3, 0), Op(4, "scalar.Legacy.Path", "int", 1) with { Guards = [3] },
            Op(5, "Copy", "int", 2));
        ImmutableArray<NamedPlan> plans = [new(Root, Site()), new(Step, Site("call.Aux.Work")), new("Aux.Work", helper)];
        ScalarComposition Library(ScalarPart part) => ScalarComposition.Create([plain, part],
            [new(path.Name, [plain.Name, part.Name, plain.Name]), new("Legacy.Unrelated", [part.Name])]);
        var other = ScalarComposition.Create([plain, legacy], [new(path.Name, [plain.Name]),
            new("Legacy.Unrelated", [legacy.Name])]);
        var admitted = Reload(new(plans, [Root], library: other));
        foreach (var part in new[] { legacy, new ScalarPart("Legacy.Loop", loop) })
        {
            var library = Library(part);
            Reject(() => new EntryPackage(plans, [Root], admitted, library), "retargeted route " + part.Name);
        }
    }

    private static void Budget()
    {
        var steps = Enumerable.Range(0, 17).Select(i => new NamedPlan("Unit.S" + i, Sum())).ToArray();
        Plan Uses(int offset, int count) => Body([Arg(1), Arg(2),
            .. Enumerable.Range(0, count).Select(i => Op(i + 3, "Fold." + steps[(offset + i) % 17].Name, "int", 1, 2))]);
        var repeated = Body([Arg(1), Arg(2), .. Enumerable.Range(3, 32)
            .Select(i => Op(i, "Fold.Unit.S0", "int", 1, i - 1))]);
        Reload(new([new(Root, repeated), steps[0]], [Root]));
        var left = new NamedPlan("Unit.Left", Uses(0, 16));
        var right = new NamedPlan("Unit.Right", Uses(1, 16));
        var shared = new NamedPlan(Root, Body(Arg(1), Arg(2), Op(3, "call.Unit.Left", "int", 1, 2),
            Op(4, "call.Unit.Right", "int", 1, 3)));
        Reload(new([left, right, .. steps], [left.Name, right.Name]));
        var same = Reload(new([shared, left, right with { Plan = left.Plan }, .. steps], [Root]));
        Reject(() => new EntryPackage([shared, left, right, .. steps], [Root], same), "17 transitive steps");
        Reject(() => new EntryPackage([new(Root, Uses(0, 17)), .. steps], [Root]), "17 direct steps");
    }

    internal static void Run()
    {
        Profiles();
        Signatures();
        Products();
        Closure();
        Linked();
        Budget();
        Console.WriteLine("PASS retained fold model, profiles, steps, closure, stale links and budget");
    }
}
