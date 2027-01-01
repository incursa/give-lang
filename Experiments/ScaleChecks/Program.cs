// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static Activity Argument() => new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
static Activity Op(int id, string name, params int[] inputs) => new(id, Form.Apply, name, "int", [.. inputs], [], []);
static Activity Const(int id, int value) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
static EntryRunner Runner(EntryPackage package, string entry, int effort = 65536) =>
    new(package.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected callback"), null, effort);

// Directly authored DAG. One shared helper, independent occurrences, a long
// chain, and many dormant definitions. No source binder can erase any of it.
static EntryPackage Direct(int count)
{
    var plans = ImmutableArray.CreateBuilder<NamedPlan>();
    plans.Add(new("Math.Step", Plan.Create([Argument(), Const(2, 1), Op(3, "Add", 1, 2)], 3)));
    plans.Add(new("Math.Pair", Plan.Create([Argument(), Op(2, "call.Math.Step", 1),
        Op(3, "call.Math.Step", 2), Op(4, "Add", 2, 3)], 4)));
    for (int i = 0; i < count; i++)
        plans.Add(new("Deep.F" + i, Plan.Create([Argument(), Op(2, "call." +
            (i == count - 1 ? "Math.Pair" : "Deep.F" + (i + 1)), 1)], 2)));
    for (int i = 0; i < count; i++)
    {
        var slots = ImmutableArray.CreateBuilder<Activity>();
        slots.Add(Argument());
        for (int j = 2; j <= 200; ++j) slots.Add(Op(j, "call.Math.Step", j - 1));
        plans.Add(new("Dormant.F" + i, Plan.Create(slots.ToImmutable(), 200)));
    }
    return new(plans.ToImmutable(), ["Deep.F0", "Math.Pair", "Dormant.F0"]);
}

static void Verify(EntryPackage app)
{
    foreach (int effort in new[] { 0, 65536 })
    {
        var runner = Runner(app, "Deep.F0", effort);
        Check(runner.Proof.Truncated, "expected a conservative proof");
        Check(runner.Run([4]) is 11 && runner.RunChecked([4]) is 11, "deep result");
        Reject<OverflowException>(() => runner.Run([int.MaxValue]));
        Reject<OverflowException>(() => runner.RunChecked([int.MaxValue]));
        Reject<OperationCanceledException>(() => runner.Run([4], new(true)));
        Reject<OperationCanceledException>(() => runner.RunChecked([4], new(true)));
        Check(runner.Run([4]) is 11, "retry");
        var pair = Runner(app, "Math.Pair", effort);
        Check(pair.Proof.Truncated == (effort == 0) && pair.Run([4]) is 11, "proof policy");
        var calls = Runner(app, "Dormant.F0", effort);
        Check(calls.Run([1]) is 200 && calls.RunChecked([1]) is 200, "shared definition");
    }
}

static void RoundTrip(int count)
{
    var package = Direct(count);
    byte[] json = package.Write();
    var model = new CheckedModel(EntryPackage.Read(json));
    byte[] listing = ModelText.Write(model), compact = CompactModel.Write(model);
    Verify(model.Package);
    foreach (var restored in new[] { ModelText.Read(listing), CompactModel.Read(compact) })
    {
        Check(json.SequenceEqual(restored.Package.Write()), "changed direct model");
        Verify(restored.Package);
    }
    Reject<InvalidDataException>(() => CompactModel.Read(compact.AsSpan(0, compact.Length - 1)));
    var cycle = new NamedPlan("Dead.Broken", Plan.Create([Argument(), Op(2, "call.Dead.Broken", 1)], 2));
    Reject<InvalidDataException>(() => new EntryPackage([.. package.Definitions, cycle], package.Exports));
    Reject<InvalidDataException>(() => Plan.Create([Argument(), Op(2, "Copy", 3)], 2));
    Console.WriteLine($"PASS direct model {package.Definitions.Length} definitions, " +
        $"{package.Definitions.Sum(p => p.Plan.Steps.Length)} slots, JSON {json.Length}, text {listing.Length}, compact {compact.Length}");
}

static void SourceAdmission()
{
    var helper = new SourceText("namespace Rates; public int Quote(int n){return n+3;}", "Rates.gv");
    var pin = GiveModule.Create("Rates", [helper]);
    var caller = new SourceText("namespace Sales; import Rates; public int main(int n){return Quote(n);}//" +
        new string('é', 1 << 19), "Sales.gv");
    int bytes = GiveProject.SourceByteCount(helper) + GiveProject.SourceByteCount(caller);
    var exact = new GiveBuildBudget(2, bytes, 2);
    var package = new GivePackage([caller], modules: [pin], budget: exact);
    Check(Runner(package.Model, "Sales.main").RunChecked([4]) is 7, "large caller with pinned library");
    foreach (var limit in new[] { exact with { Units = 1 }, exact with { SourceBytes = bytes - 1 },
        exact with { Declarations = 1 } })
        Reject<InvalidDataException>(() => new GivePackage([caller], package, modules: [pin], budget: limit));
    var tree = SyntaxTree.ParseGiveText(caller);
    var compilation = new GiveCompilation([tree], [pin]);
    Check(compilation.Model != null && compilation.Model.Write().SequenceEqual(package.Model.Write()), "supplied tree");
    var limited = new GiveCompilation([tree], [pin], budget: exact with { SourceBytes = bytes - 1 }, previous: compilation);
    Check(limited.Model == null && limited.Diagnostics is [var issue] && issue.Diagnostic.Message.Contains("--source-bytes"),
        "prior compilation bypassed source admission");

    // Reuse a single buffer to exercise a two GiB sum without allocating it.
    var block = new SourceText(new string(' ', 1 << 20));
    try
    {
        _ = new GivePackage([.. Enumerable.Repeat(block, 2048)]);
        throw new InvalidOperationException("Wrapped source byte count.");
    }
    catch (InvalidDataException e) when (e.Message.Contains("2147483648 bytes") && e.Message.Contains("--source-bytes")) { }
    Console.WriteLine("PASS pinned source budgets, supplied trees, incremental checks and wide byte totals");
}

static void Incremental()
{
    const string app = "namespace A; import B; public int Top(int n){return Get(n);} public int Other(int n){return n;}";
    const string lib = "namespace B; private int Add(int n){return n+1;} public int Get(int n){return Add(n);}";
    GivePackage Build(string code, GivePackage? old = null, params string[] entries) =>
        new([new(app, "a.gv"), new(code, "b.gv")], old, entries: entries.Length == 0 ? ["A.Top", "A.Other"] : [.. entries]);
    var first = Build(lib);
    foreach (string change in new[] { lib + " int Dead(){return 1;}", lib + " public int Extra(){return 42;}", lib.Replace("+1", "+2") })
    {
        var next = Build(change, first);
        Check(next.Model.Write().SequenceEqual(Build(change).Model.Write()), "clean vs incremental");
        Check(ReferenceEquals(next.Model.Analyze("A.Other"), first.Model.Analyze("A.Other")), "unrelated summary");
        Check(ReferenceEquals(next.Model.Analyze("A.Top"), first.Model.Analyze("A.Top")) ==
            !change.Contains("+2"), "dependent summary");
    }
    var part = new ScalarPlan(Plan.Create([Argument()], 1));
    var imports = ScalarComposition.Create([new("Part", part), new("Unused", part)],
        [new("B.Get", ["Part"]), new("B.Bonus", ["Unused"])]);
    var linked = new GivePackage([new(app, "a.gv")], library: imports);
    Check(linked.Model.Library is { Entries.Count: 1, Definitions.Count: 1 } &&
        linked.ScalarImportsFrom("a.gv").SequenceEqual(["B.Bonus", "B.Get"]), "scalar link and editor scope");
    var pure = new GivePackage([new(app, "a.gv")], linked, imports, entries: ["A.Other"]);
    Check(pure.Model.Library == null && pure.Rebound.IsEmpty, "unused library");
    var isolated = Build(lib, first, "A.Other");
    Check(isolated.Model.Definitions.Length == 1 && isolated.Rebound.IsEmpty, "narrow selection");
    Check(Build(lib, isolated).Model.Write().SequenceEqual(first.Model.Write()), "restore selection");
}

static void Loops()
{
    const string code = """
        namespace Count;
        int Inc(int n){return n+1;}
        public int More(int n){return Inc(n);}
        public int main(int n){
            var sum=0;
            for(var i=0;i<n;i++){
                if(i==2){break;}
                sum=Inc(sum);
            }
            return sum;
        }
        """;
    using var stream = new MemoryStream();
    var components = GivePackage.Catalog(GiveTextMode.Inline, [new(code, "Count.gv")], [], default, new()).ToArray();
    Check(components.Length == 1 && components[0].Definitions.Length == 4, "split private loop dependency");
    EntryCatalog.Write(components, stream);
    stream.Position = 0;
    var catalog = EntryCatalog.Read(stream);
    Check(ReferenceEquals(catalog.Load("Count.More"), catalog.Load("Count.main")), "duplicated loop helper");
    Reject<InvalidDataException>(() => catalog.Load("Count.Loop0"));
    var pure = components.Single().Link(["Count.main"], [])["Count.main"];
    var hook = code.Replace("namespace Count;", "namespace Count; ordered events int Log(int n);")
        .Replace("sum=Inc(sum);", "var receipt=Log(i); sum=sum+1;");
    var logging = new GivePackage([new(hook, "Log.gv")], entries: ["Count.main"]).Model;
    var journal = logging.Link(["Count.main"],
        [new(new("host.Count.Log", ["int"], "int", Effect.Ordered, "events"), "events")])["Count.main"];
    using var rejected = new MemoryStream();
    Reject<InvalidDataException>(() => EntryCatalog.Write([components.Single(), logging], rejected));
    Check(rejected.Length == 0, "published rejected catalog prefix");
    foreach (var route in new[] { pure, journal })
    foreach (bool guided in new[] { false, true })
    {
        var seen = new List<int>();
        int Run(int n, int calls, long visits)
        {
            var runner = new EntryRunner(route, (_, args) => { seen.Add((int)args[0]); return 1; },
                null, 0, calls);
            return (int)(guided ? runner.Run([n], default, new(visits))
                : runner.RunChecked([n], default, new(visits)));
        }
        bool ordered = ReferenceEquals(route, journal);
        Check(Run(0, 0, 0) == 0 && seen.Count == 0, "zero iterations or uncalled provider charged");
        Check(Run(1_000_000, 2, 3) == 2 && seen.SequenceEqual(ordered ? [0, 1] : Array.Empty<int>()),
            "break admitted suffix or charged private step as a call");
        seen.Clear();
        Reject<EntryCallLimitException>(() => Run(3, 1, 3));
        Check(seen.SequenceEqual(ordered ? [0] : Array.Empty<int>()), "wrong call-limit prefix");
        seen.Clear();
        Reject<IterationLimitException>(() => Run(3, 2, 1));
        Check(seen.SequenceEqual(ordered ? [0] : Array.Empty<int>()), "wrong visit-limit prefix");
    }
    Console.WriteLine("PASS private step in catalog, zero work, separate call and visit quotas, ordered prefix and exit");
}

if (args is not ([] or ["--large"] or ["--filter", "partitions" or "independent"]))
    throw new ArgumentException("Expected [--large | --filter partitions | --filter independent].");
if (args is [] or ["--large"]) PackageDefinitions();
PartitionChecks.Run();
if (args is ["--filter", "independent"]) return;
AutomaticPartitions.Run();
if (args is ["--filter", "partitions"]) return;
Loops();
SourceAdmission();
Incremental();
SharedImports.Effects();
SharedImports.Check(25);
if (args.Length > 0) { SharedImports.Check(125); SharedImports.Check(250); }
RoundTrip(65);
if (args.Length > 0) RoundTrip(400);

static void PackageDefinitions()
{
    foreach (var (name, hash) in new[]
    {
        ("Boundary", "02cd37e338693d26d2610cd2e737523757eca2dee06bb8f52d1967588ec34162"),
        ("Direct", "47f3306cfe13dcf0afe6cda293416364f7ae15271fe9a09c2227b7bef915d38b"),
        ("Trap", "49d3a376b312fe1b5b70c0efd852770279399e48e2feaa320a9b5def7c2d47b1")
    })
    {
        using var input = new StreamReader(typeof(SharedImports).Assembly.GetManifestResourceStream(name + ".gv")!);
        byte[] original = new GivePackage([new(input.ReadToEnd())]).Model.Write();
        Check(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(original)) == hash, name);
        Check(original.SequenceEqual(EntryPackage.Read(original).Write()), name + " reload");
    }
    Console.WriteLine("PASS three benchmark package hashes and canonical reloads");

    string source = "namespace Many;\n" + string.Join('\n', Enumerable.Range(0, 1024).Select(i =>
        $"private int Add{i}(int n){{return n+{i};}} public int Run{i}(int n){{return Add{i}(n);}}"));
    var app = new GivePackage([new(source)], budget: new(Declarations: 2048)).Model;
    Check(app.Definitions.Length == 2048 && app.Exports.Length == 1024, "retained helpers");
    byte[] bytes = app.Write();
    var model = new CheckedModel(EntryPackage.Read(bytes));
    byte[] compact = CompactModel.Write(model);
    foreach (var loaded in new[] { model, ModelText.Read(ModelText.Write(model)), CompactModel.Read(compact) })
    {
        Check(bytes.SequenceEqual(loaded.Package.Write()), "changed large package");
        Check(Runner(loaded.Package, "Many.Run1023").RunChecked([1]) is 1024, "last helper");
    }
    Console.WriteLine("PASS 2048 definitions through source, JSON, text and compact readers");

    Reject<InvalidDataException>(() => EntryPackage.Read(bytes.AsSpan(0, bytes.Length - 1)));
    Reject<InvalidDataException>(() => EntryPackage.Read(bytes, bytes.Length - 1));
    Check(EntryPackage.Read(bytes, bytes.Length).Definitions.Length == 2048, "exact reader budget");
    Reject<InvalidDataException>(() => new EntryPackage([], app.Exports));
    var expanded = new EntryPackage(app.Definitions, [.. app.Exports, "Many.Add0"]);
    var reopened = EntryPackage.Read(expanded.Write());
    Check(reopened.Exports.Length == 1025 && Runner(reopened, "Many.Add0").RunChecked([9]) is 9, "public entry 1025");
    Check(reopened.Link(reopened.Exports, []).Count == 1025, "link every public entry");
    Reject<InvalidDataException>(() => new EntryPackage(app.Definitions, [.. app.Exports, "Many.Run0"]));
    Reject<InvalidDataException>(() => new EntryPackage(app.Definitions.RemoveAt(0), app.Exports));
    Reject<InvalidDataException>(() => new EntryPackage([.. app.Definitions, app.Definitions[0]], app.Exports));
    foreach (string bodies in new[] { "null", "[]", "1025", "[null]", "[{}]" })
        Reject<InvalidDataException>(() => EntryPackage.Read(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"schema":"give.entries.v1","exports":["Many.Run0"],"bodies":{{bodies}}}""")));

    var add = app.Definitions.Single(d => d.Name == "Many.Add0");
    using var families = new MemoryStream();
    EntryCatalog.Write(Enumerable.Range(0, 4097).Select(i =>
    {
        string name = $"Family.Run{i}";
        return new EntryPackage([add with { Name = name }], [name]);
    }), families);
    families.Position = 0;
    var last = EntryCatalog.Read(families).Load("Family.Run4096");
    Check(Runner(last, "Family.Run4096").RunChecked([7]) is 7, "catalog family 4097");
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
        families.GetBuffer().AsSpan("give.catalog.v1\n"u8.Length), int.MaxValue);
    families.Position = 0;
    Reject<InvalidDataException>(() => EntryCatalog.Read(families));

    // Checked entries have a five-byte header, zero imports, then a 7-bit count.
    Check(compact.AsSpan(5, 3).SequenceEqual(new byte[] { 0, 0x80, 0x10 }), "compact framing");
    foreach (byte[] count in new byte[][] { [0], [0xff, 0x0f], [0x81, 0x10], [0xff, 0xff, 0xff, 0xff, 7] })
        Reject<InvalidDataException>(() => CompactModel.Read([.. compact.AsSpan(0, 6), .. count, .. compact.AsSpan(8)]));
    Reject<InvalidDataException>(() => CompactModel.Read(compact.AsSpan(0, 7)));
    Console.WriteLine("PASS malformed tables, references, export and byte bounds, compact counts and truncation");
}
