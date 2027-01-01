// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

public static class ManyChecks
{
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
            catch (T error) { checks++; return error; }
            throw new Exception($"Expected {typeof(T).Name}, check {checks + 1}");
        }
        static FrozenSource Source(Schema schema, params FrozenItem[] rows) => new(schema, rows.Length, rows);
        static (FrozenIndex Index, byte[] Frame) Write(params FrozenSource[] sources)
        {
            using var destination = new MemoryStream();
            var index = FrozenCollection.CreateMany(destination, sources);
            return (index, destination.ToArray());
        }

        var integer = FrozenShape.Scalar("int");
        var text = FrozenShape.Scalar("text");
        var array = Schema.Array(integer);
        var set = Schema.Set(text);
        var map = Schema.Map(text, integer);
        var list = Source(array, new(20), new(10));
        var words = Source(set, new("a"), new("c"), new("b"));
        var prices = Source(map, new("a", 7), new("c", 8), new("b", 9));
        var ordered = Source(map, new("a", 7), new("b", 9), new("c", 8));
        foreach (var one in new[] { list, words, prices, ordered, Source(set), Source(array), Source(map) })
        {
            using var old = new MemoryStream();
            var original = FrozenCollection.Create(old, one.Schema, one.Items);
            var (index, frame) = Write(one);
            Check(index.Pin == original.Pin && original.ReferenceAt(0) == index.ReferenceAt(0) &&
                old.ToArray().SequenceEqual(frame), "one-slot compatibility");
            Check(FrozenCollection.CreateMany(Stream.Null, [one]).Pin == index.Pin &&
                FrozenCollection.Create(Stream.Null, one.Schema, one.Items).Pin == index.Pin, "description");
        }
        var empty = Write();
        Check(empty.Index.BindingCount == 0 && empty.Index.BlobCount == 0 &&
            FrozenTable.Verify(new MemoryStream(empty.Frame), empty.Index.Pin).StoredBytes == 0, "empty index");

        int begins = 0, ends = 0;
        IEnumerable<FrozenItem> Produce()
        {
            begins++;
            try { yield return new(20); yield return new(10); }
            finally { ends++; }
        }
        var producer = new FrozenSource(array, 2, Produce());
        var equal = producer with { };
        Check(producer == equal && !ReferenceEquals(producer, equal), "equal objects");
        var (many, bytes) = Write(producer, words, prices, producer, equal, ordered);
        Check(begins == 2 && ends == 2 && many.BindingCount == 6 && many.BlobCount == 3, "identity and disposal");
        Check(many.StoredBytes == 52 + 59 + 71 && many.ReferencedBytes == 3 * 52 + 59 + 2 * 71, "totals");
        Check(many.ReferenceAt(0) == many.ReferenceAt(3) && many.ReferenceAt(3) == many.ReferenceAt(4) &&
            many.ReferenceAt(2) == many.ReferenceAt(5), "content deduplication");
        var equivalent = Write(list, words with { Items = words.Items.Reverse() }, ordered, list, list, prices);
        Check(equivalent.Frame.SequenceEqual(bytes) && equivalent.Index.Pin == many.Pin, "canonical membership");
        Check(Write(prices, words, list, list, list, ordered).Index.Pin != many.Pin &&
            Write(list with { Items = list.Items.Reverse() }).Index.Pin != Write(list).Index.Pin, "slot and row order");
        Check(FrozenCollection.CreateMany(Stream.Null, [list, words, prices, list, list, ordered]).Pin == many.Pin,
            "description preserves slot order");

        var table = FrozenTable.Load(new MemoryStream(bytes), many.Pin, new());
        var package = new EntryPackage([new("Test.Total", Plan.Create([
            new(1, Form.Argument, "Parameter", "text", [], [], [], Literal: 0),
            new(2, Form.Apply, "host.Tables.C5.Get", "int", [1], [], []),
            new(3, Form.Apply, "host.Tables.C3.Count", "int", [], [], []),
            new(4, Form.Apply, "Add", "int", [2, 3], [], [])
        ], 4))], ["Test.Total"]);
        var query = FrozenQuery.Create(package, [array, set, map, array, array, map], many);
        var slots = query.Open(table, query.Pin);
        Check(slots[0].At(0).Equals(20) && slots[1].Contains("b") && ReferenceEquals(slots[0], slots[4]) &&
            ReferenceEquals(slots[2], slots[5]), "verified shared binding");
        var reader = new FrozenQueryRunner(FrozenQuery.Read(query.Write(), table.Index), table, query.Pin);
        Check(reader.Run(["b"]).Equals(11) && reader.RunChecked(["b"]).Equals(11), "checked query");

        // Every impossible lower bound must fail before any producer starts.
        using var untouched = new MemoryStream();
        var fault = new IOException("Producer fault");
        IEnumerable<FrozenItem> Never()
        {
            yield return new(1);
            throw fault;
        }
        int opens = 0;
        IEnumerable<FrozenItem> Guard()
        {
            opens++;
            foreach (var item in Never()) yield return item;
        }
        var probe = new FrozenSource(array, 2, Guard());
        var second = new FrozenSource(map, 1, Guard());
        void Denied(FrozenTableLimits policy, params FrozenSource[] sources) =>
            Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(untouched, sources, tableLimits: policy));
        Denied(new(Bindings: 1), probe, probe);
        Denied(new(Blobs: 1), probe, second);
        Denied(new(BlobBytes: 51), probe);
        Denied(new(BuildBytes: 103), probe, probe with { });
        Denied(new(StoredBytes: 103), probe, second);
        Denied(new(ReferencedBytes: 103), probe, probe);
        Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(untouched, [probe, second], new(Count: 1)));
        Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(untouched, [probe], new(Bytes: 51)));
        Reject<ArgumentOutOfRangeException>(() => FrozenCollection.CreateMany(untouched, [probe], tableLimits: new(Blobs: -1)));
        foreach (var invalid in new FrozenSource[] { null!, second with { Schema = null! }, second with { Items = null! },
            second with { Count = -1 }, second with { Count = (1 << 20) + 1 } })
            Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [probe, invalid]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, new FrozenSource[FrozenIndex.MaxBindings + 1]));
        // Large declarations exercise wide accounting without generating any rows.
        var wide = probe with { Count = 1 << 20 };
        var over = Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(untouched,
            Enumerable.Range(0, 513).Select(_ => wide with { }).ToArray(),
            tableLimits: new(ReferencedBytes: long.MaxValue, BuildBytes: int.MaxValue)));
        Check(over.Resource == "BuildBytes" && over.Required == 513L * (44 + (4 << 20)), "wide build accounting");
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched,
            Enumerable.Repeat(wide, FrozenIndex.MaxBindings).ToArray()));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched,
            Enumerable.Range(0, FrozenIndex.MaxBlobs + 1).Select(i => probe with { Count = i }).ToArray()));
        Reject<ArgumentException>(() => FrozenCollection.CreateMany(new MemoryStream([1]), [probe]));
        Reject<ArgumentException>(() => FrozenCollection.CreateMany(new MemoryStream([], false), [probe]));
        Reject<OperationCanceledException>(() => FrozenCollection.CreateMany(untouched, [probe], token: new(true)));
        Check(opens == 0 && untouched.Length == 0, "preflight performed work");

        var exact = new FrozenTableLimits(Blobs: 1, Bindings: 3, BlobBytes: 52, StoredBytes: 52,
            ReferencedBytes: 156, BuildBytes: 104);
        var twice = FrozenCollection.CreateMany(Stream.Null, [list, list, list with { }], new(2, 52), exact);
        Check(twice.StoredBytes == 52 && twice.ReferencedBytes == 156, "separate byte ledgers");
        Check(FrozenCollection.CreateMany(Stream.Null, [list, list], tableLimits: exact with { BuildBytes = 52 })
            .BindingCount == 2, "identity shares build cost");
        var changed = Source(array, new(20), new(11));
        Denied(exact with { StoredBytes = 104 }, list, changed);
        Denied(exact with { Blobs = 2 }, list, changed);
        Denied(new(BuildBytes: 141), prices, ordered);
        Check(FrozenCollection.CreateMany(Stream.Null, [prices, ordered], tableLimits:
            new(Blobs: 1, StoredBytes: 71, ReferencedBytes: 142, BuildBytes: 142)).BlobCount == 1, "exact variable quotas");

        // The current item must leave enough bytes for the next row and
        // each later producer, even when no actual sizes are known yet.
        int pulled = 0;
        IEnumerable<FrozenItem> FirstOnly()
        {
            pulled++;
            yield return new("long");
            throw new Exception("Read beyond remaining budget");
        }
        var variable = new FrozenSource(Schema.Array(text), 2, FirstOnly());
        Denied(new(BuildBytes: 107), variable, probe);
        Denied(new(StoredBytes: 107), variable, probe);
        Denied(new(ReferencedBytes: 111), variable, variable);
        Check(pulled == 3 && opens == 0 && untouched.Length == 0, "reserved lower bounds");
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [producer with { Count = 1 }]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [producer with { Count = 3 }]));
        Check(begins == 4 && ends == 4, "dispose on arity failure");
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [list, Source(map, new("a", 1), new("a", 2))]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [Source(set, new("x"), new("x"))]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [Source(array, new FrozenItem(1L))]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [Source(map, new FrozenItem("key"))]));
        Reject<InvalidDataException>(() => FrozenCollection.CreateMany(untouched, [Source(array, new FrozenItem(1, 2))]));
        using var stop = new CancellationTokenSource();
        IEnumerable<FrozenItem> Interrupt()
        {
            yield return new(1);
            stop.Cancel();
            yield return new(2);
        }
        Reject<OperationCanceledException>(() => FrozenCollection.CreateMany(untouched,
            [list, new(array, 2, Interrupt()), probe], token: stop.Token));
        Check(ReferenceEquals(fault, Reject<IOException>(() =>
            FrozenCollection.CreateMany(untouched, [list, new(array, 2, Never())]))), "producer fault identity");
        Check(untouched.Length == 0 && opens == 0, "no partial producer publication");

        FrozenSource[] vector = [list, words];
        IEnumerable<FrozenItem> Replace()
        {
            vector[1] = probe;
            yield return new(20);
            yield return new(10);
        }
        vector[0] = new(array, 2, Replace());
        Check(Write(vector).Frame.SequenceEqual(Write(list, words).Frame) && opens == 0, "descriptor snapshot");

        var model = new GivePackage([new("""
            namespace Test;
            public record Price{int n;string name;}
            public Price Build(int n){return Price(n,"name");}
            """, "Price.gv")], recordEntries: ["Test.Build"]).Model;
        var shape = FrozenShape.Record(model, "Test.Build");
        var record = Source(Schema.Array(shape), new FrozenItem(shape.Row(5, "cost")));
        Reject<FrozenTableLimitException>(() => FrozenCollection.CreateMany(untouched,
            [record with { Items = Guard() }], tableLimits: new(BuildBytes: 51)));
        Check(opens == 0, "record minimum includes every field");
        var records = Write(record, record);
        var resident = FrozenTable.Load(new MemoryStream(records.Frame), records.Index.Pin, new());
        var collection = FrozenCollection.Open(resident, 1, records.Index.ReferenceAt(1), record.Schema);
        Check(((FrozenRow)collection.At(0))["name"].Equals("cost"), "typed record");

        const int mib = 1 << 20;
        var four = new FrozenSource(array, mib - 11, Enumerable.Range(0, mib - 11).Select(i => new FrozenItem(i)));
        IEnumerable<FrozenItem> Chunks()
        {
            var buffer = new byte[mib];
            for (int i = 0; i < 16; i++)
            {
                buffer[0] = (byte)i;
                yield return new(i == 15 ? buffer[..^108] : buffer);
            }
        }
        var sixteen = new FrozenSource(Schema.Array(FrozenShape.Scalar("bytes")), 16, Chunks());
        FrozenSource[] large = [four, sixteen, four];
        var policy = new FrozenTableLimits(Blobs: 2, Bindings: 3, StoredBytes: 20L * mib, BuildBytes: 20L * mib,
            ReferencedBytes: 24L * mib);
        var described = FrozenCollection.CreateMany(Stream.Null, large, tableLimits: policy);
        using var stream = new MemoryStream(20 * mib + 1024);
        var written = FrozenCollection.CreateMany(stream, large, tableLimits: policy);
        Check(written.Pin == described.Pin && written.LengthAt(0) == 4 * mib && written.LengthAt(1) == 16 * mib &&
            written.ReferenceAt(0) == written.ReferenceAt(2), "large shared slots");
        stream.Position = 0;
        var loaded = FrozenTable.Load(stream, described.Pin, policy);
        var numbers = FrozenCollection.Open(loaded, 2, described.ReferenceAt(2), array);
        var blocks = FrozenCollection.Open(loaded, 1, described.ReferenceAt(1), sixteen.Schema);
        Check(numbers.At(mib - 12).Equals(mib - 12) && ((byte[])blocks.At(0))[0] == 0 &&
            ((byte[])blocks.At(15))[0] == 15, "one-pass mutable buffers");
        return checks;
    }
}
