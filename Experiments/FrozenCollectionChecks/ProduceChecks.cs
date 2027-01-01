// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

// Only the producers use Give source. The reader is a separate, closed
// computation built directly from the model, with no producer dependency.
public static class ProduceChecks
{
    private const string Source = """
        namespace Seeds;
        private int Multiply(int n) { return n * n; }
        public int Square(int i) {
            if (i == 4) { return 100 / (4 - i); }
            return Multiply(i + 1);
        }
        public record Pair { char key; uint weight; requires Valid; }
        private bool Valid(char key, uint weight) { return key != '!'; }
        public Pair Code(int i) {
            if (i == 2) { return Pair('!', (uint)0); }
            var key = if (i == 0) { (char)128640 } else { 'A' };
            return Pair(key, (uint)(4294967295 - (long)i));
        }
        public string Tag(int i) {
            if (i == 0) { return "sale"; }
            return "Å";
        }
        """;

    private static EntryPackage Compile(string source)
    {
        var build = new GivePackage([new(source, "Seeds.gv")],
            entries: ["Seeds.Square", "Seeds.Tag"], recordEntries: ["Seeds.Code"]);
        return EntryPackage.Read(build.Model.Write());
    }

    private const string Read = "Live.Read";
    private static EntryPackage Reader()
    {
        const string output = "record.Item.square.int.echo.int.weight.uint.member.bool@unit.Live";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);
        var body = Plan.Create([
            Arg(1, "int"), Arg(2, "char"), Arg(3, "text"),
            Op(4, "host.Tables.C0.Get", "int", 1),
            Op(5, "host.Tables.C3.Get", "int", 1),
            Op(6, "host.Tables.C1.Get", "uint", 2),
            Op(7, "host.Tables.C2.Contains", "bool", 3),
            Op(8, "Record", output, 4, 5, 6, 7)
        ], 8);
        return new([new(Read, body)], [Read], null, null, [new(Read, ["int", "char", "text"], output)]);
    }

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        T Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T e) { checks++; return e; }
            throw new Exception($"Expected {typeof(T).Name} at producer check {checks + 1}");
        }

        var package = Compile(Source);
        var bound = package.Link(package.Exports, []);
        EntryRunner Runner(string name, int limit) => new(bound["Seeds." + name],
            static (_, _) => throw new Exception("Unexpected producer host."), null, 0, limit);

        var array = Schema.Array(FrozenShape.Scalar("int"));
        var map = Schema.Map(FrozenShape.Scalar("char"), FrozenShape.Scalar("uint"));
        var set = Schema.Set(FrozenShape.Scalar("text"));
        ImmutableArray<Schema> schemas = [array, map, set, array];

        // A shared budget spans all producers. Charge a visit before entering
        // each checked body, independently of its output size and private calls.
        FrozenIndex Build(Stream target, CheckedWorkMeter meter, int squares = 4, int pairs = 2,
            int tags = 2, int callLimit = 8)
        {
            IEnumerable<FrozenItem> Rows(EntryRunner runner, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    meter.Charge(new(0, 1, 0));
                    object value = runner.RunChecked([i], default, null, meter);
                    yield return value is PublishedRecord pair
                        ? new(pair.Fields["key"], pair.Fields["weight"]) : new(value);
                }
            }
            var numbers = new FrozenSource(array, squares, Rows(Runner("Square", callLimit), squares));
            var codes = new FrozenSource(map, pairs, Rows(Runner("Code", callLimit), pairs));
            var words = new FrozenSource(set, tags, Rows(Runner("Tag", callLimit), tags));
            return FrozenCollection.CreateMany(target, [numbers, codes, words, numbers]);
        }

        static CheckedWorkMeter Budget(int visits = 8) => new(new(4096, visits, 4096));
        var meter = Budget();
        using var frame = new MemoryStream();
        var index = Build(frame, meter);
        Check(meter.Used.Iterations == 8 && meter.OutputUsed == 4 * 4 + 2 * 8 + 4 + 2, "producer debits");
        Check(index.BindingCount == 4 && index.BlobCount == 3 && index.ReferenceAt(0) == index.ReferenceAt(3),
            "producer alias");
        var approved = FrozenQuery.Create(Reader(), schemas, index);
        frame.Position = 0;
        var table = FrozenTable.Load(frame, index.Pin, new());
        byte[] wire = approved.Write();
        Check(!Encoding.UTF8.GetString(wire).Contains("Seeds", StringComparison.Ordinal), "deployed producer");
        var imported = FrozenQuery.Read(wire, table.Index);
        // Independently check slot identity. The runner does its own admission.
        var windows = imported.Open(table, approved.Pin);
        Check(ReferenceEquals(windows[0], windows[3]), "alias materialization");
        var runner = new FrozenQueryRunner(imported, table, approved.Pin);
        foreach (bool guided in new[] { false, true })
        {
            PublishedRecord ReadRow(int i, Rune key, string tag) => (PublishedRecord)(guided
                ? runner.Run([i, key, tag]) : runner.RunChecked([i, key, tag]));
            var first = ReadRow(3, new Rune(128640), "Å").Fields;
            Check(first["square"].Equals(16) && first["echo"].Equals(16) &&
                first["weight"].Equals(uint.MaxValue) && first["member"].Equals(true), "terminal row");
            var second = ReadRow(0, new Rune('A'), "A\u030a").Fields;
            Check(second["square"].Equals(1) && second["echo"].Equals(1) &&
                second["weight"].Equals(uint.MaxValue - 1) && second["member"].Equals(false), "first row");
            var middle = ReadRow(1, new Rune('A'), "sale").Fields;
            Check(middle["square"].Equals(4) && middle["member"].Equals(true), "second generated tag");
            Reject<ArgumentOutOfRangeException>(() => ReadRow(4, new Rune('A'), "sale"));
            Reject<ArgumentOutOfRangeException>(() => ReadRow(0, new Rune('!'), "sale"));
        }

        // Source checking covers a never-requested declaration and a branch
        // outside every valid row. No malformed body reaches enumeration.
        foreach (string invalid in new[]
        {
            Source + "\nprivate int NeverSelected(int i) { return Missing(i); }",
            Source.Replace("100 / (4 - i)", "Multiply(true)", StringComparison.Ordinal)
        })
        {
            var error = Reject<InvalidDataException>(() => Compile(invalid));
            Check(error.InnerException is GiveSourceError { File.Path: "Seeds.gv" }, "source diagnostic");
        }

        // No publication on failure, even if an eventual consumer would
        // select a different row. One failure happens after two whole slots.
        using var rejected = new MemoryStream();
        var shortBudget = Budget(7);
        var refusal = Reject<CheckedWorkLimitException>(() => Build(rejected, shortBudget));
        Check(refusal.Resource == "iteration" && shortBudget.Used.Iterations == 7, "aggregate visit refusal");
        var outputQuota = new CheckedWorkMeter(new(4096, 8, 4096), outputLimit: meter.OutputUsed - 1);
        var output = Reject<CheckedWorkLimitException>(() => Build(rejected, outputQuota));
        Check(output.Resource == "output byte", "late output refusal");
        Reject<EntryCallLimitException>(() => Build(rejected, Budget(), callLimit: 0));
        Reject<DivideByZeroException>(() => Build(rejected, Budget(9), squares: 5));
        var invalidPair = Budget(9);
        Reject<ContractException>(() => Build(rejected, invalidPair, pairs: 3));
        Check(invalidPair.Used.Iterations == 7 && invalidPair.OutputUsed == 32, "rejected row was published");
        Reject<InvalidDataException>(() => Build(rejected, Budget(9), tags: 3));
        Check(rejected.Length == 0, "partially published frame");
        var rebuilt = Build(rejected, Budget(), callLimit: 1);
        Check(rebuilt.Pin == index.Pin && frame.ToArray().SequenceEqual(rejected.ToArray()),
            "clean deterministic retry");
        return checks;
    }
}
