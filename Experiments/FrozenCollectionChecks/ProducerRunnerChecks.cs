// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class ProducerRunnerChecks
{
    private const string Source = """
        namespace Seed;
        public record Amount { int cents; string label; requires Valid; }
        private bool Valid(int cents, string label) { return cents >= 0; }
        public record Price { Amount amount; bytes code; lines tags; bytes echo; }
        private int Discount(int i) { return 2 - i; }
        public Price Build(int i) {
            var code = Byte(i);
            return Price(Amount(Discount(i), "Å"), code, SplitLines("sale"), code);
        }
        public int Key(int i) { return Discount(i); }
        public int Same(int i) { return 1; }
        public int Divide(int i) { return 12 / (1 - i); }
        public int Large(int i) { return 2147483647 + i; }
        public int Lookup(int i) { return ByteAt(Utf8("A"), i); }
        public bytes Window(int i) { return Retain(Slice(Utf8("A"), i, 1)); }
        public bytes AsBytes(int i) { return Unhex(if (i == 0) { "ab" } else { "zz" }); }
        public int Steps(int i) {
            var sum = 0;
            for (var j = 0; j < i; j++) { sum = sum + j; }
            return sum;
        }
        public int Wrong(bool flag) { return 0; }
        public int Two(int x, int y) { return x + y; }
        """;

    private static EntryPackage Compile(string source) => new GivePackage([new(source, "Seed.gv")],
        entries: ["Seed.Key", "Seed.Same", "Seed.Divide", "Seed.Large", "Seed.Lookup",
            "Seed.Window", "Seed.AsBytes", "Seed.Steps", "Seed.Wrong", "Seed.Two"], recordEntries: ["Seed.Build"]).Model;

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        T Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T e) { checks++; return e; }
            throw new Exception($"Expected {typeof(T).Name} at producer runner check {checks + 1}");
        }

        var package = Compile(Source);
        const string key = "Seed.Key", build = "Seed.Build";
        static CheckedWorkMeter Budget(long visits = 100, long output = 4096) => new(new(32768, visits, 65536), output);
        FrozenSource Rows(CheckedWorkMeter work, FrozenKind kind, int count, string first, string? second = null) =>
            FrozenProducer.Create(package, kind, count, first, second, work);
        var meter = Budget(12, 3 * (16 + 20 + 4 + 16));
        var prices = Rows(meter, FrozenKind.Array, 3, build);
        var map = Rows(meter, FrozenKind.Map, 3, key, build);
        var set = Rows(meter, FrozenKind.Set, 3, key);
        var independent = Rows(meter, FrozenKind.Array, 3, build);
        var price = FrozenShape.Record(package, build);
        Check(prices.Schema.ElementOrKey.TypeId == price.TypeId && map.Schema.MapValue?.TypeId == price.TypeId,
            "nominal record identity");
        var changed = Compile(Source.Replace("cents >= 0", "cents >= 1", StringComparison.Ordinal));
        var newer = FrozenProducer.Create(changed, FrozenKind.Array, 0, build, null, meter);
        Check(newer.Schema.ElementOrKey.Port == price.Port && newer.Schema.ElementOrKey.TypeId != price.TypeId,
            "changed validator retained stale identity");
        Check(meter.Used == default && meter.OutputUsed == 0, "declaration ran bodies");
        using var frame = new MemoryStream();
        var index = FrozenCollection.CreateMany(frame, [prices, map, set, prices, independent]);
        Check(meter.Used.Iterations == 12 && meter.OutputUsed == meter.OutputLimit, "aliased visits or publications");
        Check(index.BindingCount == 5 && index.BlobCount == 3 && index.ReferenceAt(0) == index.ReferenceAt(3) &&
            index.ReferenceAt(0) == index.ReferenceAt(4), "distinct builds or alias slots");
        frame.Position = 0;
        var table = FrozenTable.Load(frame, index.Pin, new());
        FrozenCollection Open(int i, FrozenSource source) => FrozenCollection.Open(table, i, index.ReferenceAt(i), source.Schema);
        var list = Open(0, prices);
        var lookup = Open(1, map);
        var keys = Open(2, set);
        for (int i = 0; i < 3; i++)
        {
            var row = (FrozenRow)list.At(i);
            var amount = (FrozenRow)row["amount"];
            Check((int)amount["cents"] == 2 - i && (string)amount["label"] == "Å", "nested value");
            ((byte[])row["code"])[0] = 255;
            ((string[])row["tags"])[0] = "changed";
            Check(((byte[])row["code"])[0] == i && ((byte[])row["echo"])[0] == i &&
                ((string[])row["tags"])[0] == "sale", "mutable row alias");
            Check((int)keys.KeyAt(i) == i && keys.Contains(i) && (int)lookup.KeyAt(i) == i &&
                lookup.TryGet(i, out var found) && ((byte[])((FrozenRow)found)["code"])[0] == 2 - i,
                "canonical order and key association");
        }
        Check(!lookup.Contains(9) && !keys.Contains(9), "missing key");

        using var rejected = new MemoryStream();
        void Failed(string first, string? second, int at, ScalarFailure reason, long published)
        {
            var m = Budget();
            var source = Rows(m, second == null ? FrozenKind.Array : FrozenKind.Map, at + 1, first, second);
            Check(m.Used == default, "eager producer");
            var e = Reject<InvalidDataException>(() => FrozenCollection.CreateMany(rejected, [source]));
            Check(e.Message.Contains($"'{second ?? first}' at index {at}", StringComparison.Ordinal) &&
                e.Message.Contains(reason.ToString(), StringComparison.Ordinal) &&
                e.InnerException != null && ScalarRunner.Classify(e.InnerException) == reason, "failure detail " + e.Message);
            Check(rejected.Length == 0 && m.Used.Iterations == at + 1 && m.OutputUsed == published,
                "fault publication or debit");
        }
        Failed(build, null, 3, ScalarFailure.Contract, 48);
        Failed(key, build, 3, ScalarFailure.Contract, 64);
        Failed("Seed.Divide", null, 1, ScalarFailure.DivisionByZero, 4);
        Failed(key, "Seed.Large", 1, ScalarFailure.Overflow, 12);
        Failed("Seed.Lookup", null, 1, ScalarFailure.InvalidValue, 4);
        Failed("Seed.Window", null, 1, ScalarFailure.Bounds, 1);
        Failed("Seed.AsBytes", null, 1, ScalarFailure.InvalidValue, 1);

        // Admission applies before the first row, including for empty inputs.
        var idle = Budget(0, 0);
        foreach (var (kind, first, second) in new (FrozenKind, string, string?)[]
        {
            ((FrozenKind)99, key, null), (FrozenKind.Array, key, key), (FrozenKind.Set, key, key),
            (FrozenKind.Map, key, null), (FrozenKind.Map, key, ""), (FrozenKind.Array, "", null),
            (FrozenKind.Map, build, key), (FrozenKind.Set, build, null), (FrozenKind.Map, key, "Seed.Wrong"),
            (FrozenKind.Array, "Seed.Two", null), (FrozenKind.Array, "Seed.Discount", null),
            (FrozenKind.Map, "Seed.Wrong", build), (FrozenKind.Map, key, "Seed.Absent")
        })
            Reject<InvalidDataException>(() => Rows(idle, kind, 0, first, second));
        Reject<InvalidDataException>(() => Rows(idle, FrozenKind.Array, -1, key));
        Reject<InvalidDataException>(() => Rows(idle, FrozenKind.Array, (1 << 20) + 1, key));
        Reject<ArgumentNullException>(() => FrozenProducer.Create(null!, FrozenKind.Array, 1, key, null, idle));
        Reject<ArgumentNullException>(() => FrozenProducer.Create(package, FrozenKind.Array, 1, key, null, null!));
        var maximum = Rows(idle, FrozenKind.Array, 1 << 20, key);
        Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(rejected, [maximum], new(Count: 10)));
        Check(FrozenCollection.CreateMany(Stream.Null, [newer]).StoredBytes == 44, "zero rows");

        var arg = new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        var identity = Plan.Create([arg], 1);
        void Forbidden(EntryPackage outside) => Reject<InvalidDataException>(() =>
            FrozenProducer.Create(outside, FrozenKind.Array, 0, key, null, idle));
        var library = ScalarComposition.Create([new("Part.Id", new(identity))], [new("Lib.Id", ["Part.Id"])]);
        Forbidden(new([new(key, identity)], [key], library: library));
        var host = new Activity(2, Form.Apply, "host.Tables.C0.Get", "int", [1], [], []);
        foreach (var activity in new[]
        {
            host, host with { Effect = Effect.Read },
            host with { Effect = Effect.Ordered, Resource = "audit", Groups = ["one"] }
        })
        {
            var dormant = Plan.Create([arg, activity], 1);
            Forbidden(new([new(key, dormant)], [key]));
            Forbidden(new([new(key, identity), new("Seed.Dormant", dormant)], [key]));
        }
        Check(idle.Used == default && idle.OutputUsed == 0, "admission executed work");

        // One source per declaration, even if the results coincide. The two
        // uses of an identical function in a map still publish independently.
        var same = Budget(2, 16);
        var doubleUse = Rows(same, FrozenKind.Map, 2, key, key);
        var repeat = FrozenCollection.CreateMany(Stream.Null, [doubleUse, doubleUse]);
        Check(same.Used.Iterations == 2 && same.OutputUsed == 16 && repeat.StoredBytes == 60, "map calls");
        foreach (var kind in new[] { FrozenKind.Set, FrozenKind.Map })
        {
            var work = Budget(2);
            var duplicate = Rows(work, kind, 2, "Seed.Same", kind == FrozenKind.Map ? key : null);
            var error = Reject<InvalidDataException>(() => FrozenCollection.CreateMany(rejected, [duplicate]));
            Check(error.Message.Contains("Duplicate", StringComparison.Ordinal) && work.Used.Iterations == 2,
                "duplicate key admission");
        }
        var failingKey = Budget(2);
        var keyFirst = Rows(failingKey, FrozenKind.Map, 2, "Seed.Divide", "Seed.Large");
        var fault = Reject<InvalidDataException>(() => FrozenCollection.CreateMany(rejected, [keyFirst]));
        Check(fault.InnerException is DivideByZeroException && failingKey.OutputUsed == 8, "key failure ordering");

        void Quota(CheckedWorkMeter work, string expected, params FrozenSource[] sources)
        {
            var limit = Reject<CheckedWorkLimitException>(() => FrozenCollection.CreateMany(rejected, sources));
            Check(limit.Resource == expected && rejected.Length == 0, "quota " + expected);
        }
        var visits = Budget(2);
        var start = Rows(visits, FrozenKind.Set, 2, key);
        var last = Rows(visits, FrozenKind.Array, 1, build);
        Quota(visits, "iteration", start, start, last);
        Check(visits.Used.Iterations == 2 && visits.OutputUsed == 8, "precharge across slots");
        var none = Budget(0);
        Quota(none, "iteration", Rows(none, FrozenKind.Array, 1, key));
        Check(none.Used == default && none.OutputUsed == 0, "no body on visit refusal");
        var denied = new CheckedWorkMeter(new(0, 1, 0));
        Quota(denied, "slot", Rows(denied, FrozenKind.Array, 1, key));
        Check(denied.Used == new CheckedWork(0, 1, 0), "row before body");
        var data = new CheckedWorkMeter(new(256, 1, 0));
        Quota(data, "data byte", Rows(data, FrozenKind.Array, 1, "Seed.AsBytes"));
        var payload = new CheckedWorkMeter(new(256, 1, 256), payloadLimit: 1);
        Quota(payload, "result payload byte", Rows(payload, FrozenKind.Array, 1, build));
        var output = Budget(1, 19);
        Quota(output, "output byte", Rows(output, FrozenKind.Map, 1, key, build));
        Check(output.OutputUsed == 19, "aliased fields charge per occurrence");
        var steps = Budget(6, 12);
        FrozenCollection.CreateMany(Stream.Null, [Rows(steps, FrozenKind.Array, 3, "Seed.Steps")]);
        Check(steps.Used.Iterations == 6 && steps.OutputUsed == 12, "loop plus rows");
        var shortSteps = Budget(5);
        Quota(shortSteps, "iteration", Rows(shortSteps, FrozenKind.Array, 3, "Seed.Steps"));
        Check(shortSteps.OutputUsed == 8, "incomplete row charged output");

        using var stop = new CancellationTokenSource();
        var interrupted = Budget();
        var cancelable = FrozenProducer.Create(package, FrozenKind.Array, 2, key, null, interrupted, stop.Token);
        using var cursor = cancelable.Items.GetEnumerator();
        Check(cursor.MoveNext() && (int)cursor.Current.Item == 2, "first row");
        stop.Cancel();
        Check(Reject<OperationCanceledException>(() => cursor.MoveNext()).CancellationToken == stop.Token &&
            interrupted.Used.Iterations == 1, "between rows");
        Reject<OperationCanceledException>(() => FrozenProducer.Create(package, FrozenKind.Array, 0, key, null, idle, stop.Token));
        Check(rejected.Length == 0, "failure published partial table");

        // Destructive edits to the caller's own backing arrays after binding
        // cannot change the prepared body, the result contract or its pin.
        var detached = EntryPackage.Read(package.Write());
        var saved = FrozenProducer.Create(detached, FrozenKind.Array, 3, build, null, Budget());
        ImmutableCollectionsMarshal.AsArray(detached.RecordResults[build].Inputs)![0] = "bool";
        Reject<InvalidDataException>(() => FrozenProducer.Create(detached, FrozenKind.Array, 0, build, null, idle));
        ImmutableCollectionsMarshal.AsArray(detached.Analyze(build).Plan.Steps)![0] = null!;
        Check(FrozenCollection.CreateMany(Stream.Null, [saved]).ReferenceAt(0) == index.ReferenceAt(0),
            "producer borrowed caller-owned state");

        // A table may exceed the owned value limit. Each independent call
        // still publishes an ordinary 4 KiB payload and pays for it in full.
        const int rows = 1024, width = 4096;
        string body = $$"""
            namespace Batch;
            public bytes Block(int i) { return Utf8("{{new string('x', width)}}"); }
            """;
        var blocks = new GivePackage([new(body, "Batch.gv")], entries: ["Batch.Block"]).Model;
        var large = new CheckedWorkMeter(new(16384, rows, 32 << 20), rows * width, width);
        var pages = FrozenProducer.Create(blocks, FrozenKind.Array, rows, "Batch.Block", null, large);
        var result = FrozenCollection.CreateMany(Stream.Null, [pages, pages]);
        Check(result.StoredBytes == 44L + rows * (4 + width) && result.BlobCount == 1 &&
            large.Used.Iterations == rows && large.OutputUsed == rows * width, "large checked build");
        var bytes = Enumerable.Repeat((byte)'x', width).ToArray();
        var expected = FrozenCollection.Create(Stream.Null, pages.Schema, Enumerable.Repeat(new FrozenItem(bytes), rows));
        Check(expected.ReferenceAt(0) == result.ReferenceAt(0), "independent payload digest");
        return checks;
    }
}
