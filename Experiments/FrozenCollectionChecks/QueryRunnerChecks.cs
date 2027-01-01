// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

public static class QueryRunnerChecks
{
    private const string Entry = "Sales.Read";
    private const string ArrayGet = "host.Tables.C0.Get";
    private const string MapGet = "host.Tables.C2.Get";

    private static Activity Arg(int i, string type = "int") =>
        new(i, Form.Argument, "Parameter", type, [], [], [], Literal: i - 1);
    private static Activity Number(int i, int n) => new(i, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Op(int i, string name, string type, params int[] inputs) =>
        new(i, Form.Apply, name, type, [.. inputs], [], []);
    private static EntryPackage Reader(params Activity[] steps) =>
        new([new(Entry, Plan.Create([.. steps], steps.Length))], [Entry]);

    private static byte[] Payload(Schema schema, params FrozenItem[] rows)
    {
        using var output = new MemoryStream();
        var index = FrozenCollection.Create(output, schema, rows);
        output.Position = 0;
        return FrozenTable.Load(output, index.Pin, new()).Resolve(0, index.ReferenceAt(0)).ToArray();
    }

    private static FrozenTable Store(ImmutableArray<Schema> schemas, params byte[][] payloads)
    {
        var data = new Dictionary<FrozenBlob, byte[]>();
        var bindings = new FrozenBinding[payloads.Length];
        for (int i = 0; i < payloads.Length; i++)
        {
            var bytes = payloads[i];
            var blob = new FrozenBlob(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            data[blob] = bytes;
            bindings[i] = new(blob, schemas[i].TypeId, 0, bytes.Length);
        }
        using var stream = new MemoryStream();
        var index = FrozenTable.Create(stream, bindings, blob => new MemoryStream(data[blob], false), new());
        stream.Position = 0;
        return FrozenTable.Load(stream, index.Pin, new());
    }

    private static FrozenQueryRunner Bind(EntryPackage package, ImmutableArray<Schema> schemas, FrozenTable table)
    {
        // This fixture is its own trusted producer. Exercise a separate import.
        var build = FrozenQuery.Create(package, schemas, table.Index);
        var imported = FrozenQuery.Read(build.Write(), table.Index);
        return new(imported, table, build.Pin);
    }

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        T Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T error) { checks++; return error; }
            throw new Exception($"Expected {typeof(T).Name}");
        }
        static object Invoke(FrozenQueryRunner runner, bool guided, params object[] input) =>
            guided ? runner.Run(input) : runner.RunChecked(input);

        var integer = FrozenShape.Scalar("int");
        var array = Schema.Array(integer);
        var set = Schema.Set(FrozenShape.Scalar("text"));
        var map = Schema.Map(integer, integer);
        ImmutableArray<Schema> schemas = [array, set, map, array];
        var quantities = Payload(array, new(14), new(27));
        var keys = Payload(set, new("blue"), new("yes"));
        var prices = Payload(map, new FrozenItem(7, 91));
        var table = Store(schemas, quantities, keys, prices, quantities);
        FrozenQueryRunner BindInts(EntryPackage program) => Bind(program, schemas, table);

        var get = Reader(Arg(1), Op(2, ArrayGet, "int", 1));
        var approved = FrozenQuery.Create(get, schemas, table.Index);
        var opened = approved.Open(table, approved.Pin);
        Check(ReferenceEquals(opened[0], opened[3]), "repeated reference");
        var replacement = Store(schemas, quantities, keys, Payload(map, new FrozenItem(7, 92)), quantities);
        Reject<InvalidDataException>(() => new FrozenQueryRunner(approved, replacement, approved.Pin));
        Reject<InvalidDataException>(() => new FrozenQueryRunner(approved, table, table.Index.Pin));
        Reject<InvalidDataException>(() => new FrozenQueryRunner(approved, table, null!));
        Reject<FrozenTableLimitException>(() => new FrozenQueryRunner(approved, table, approved.Pin, new(Count: 1), default));
        var stop = new CancellationToken(true);
        Reject<OperationCanceledException>(() => new FrozenQueryRunner(approved, table, approved.Pin, stop));
        // Slot 1 is not used. A valid outer frame and pin cannot hide bad UTF-8 there.
        byte[] corrupt = [.. keys];
        corrupt[^1] = 255;
        var malformed = Store(schemas, quantities, corrupt, prices, quantities);
        var bad = FrozenQuery.Create(get, schemas, malformed.Index);
        Reject<InvalidDataException>(() => new FrozenQueryRunner(bad, malformed, bad.Pin));

        // Mutating detached snapshots cannot redirect approved operations.
        ImmutableCollectionsMarshal.AsArray(approved.Package.Definitions[0].Plan.Steps)![1] = null!;
        ImmutableCollectionsMarshal.AsArray(approved.Schemas)![0] = map;
        ImmutableCollectionsMarshal.AsArray(approved.References)![0] = default;
        var indexed = new FrozenQueryRunner(approved, table, approved.Pin);
        var combined = Reader(Arg(1), Op(2, ArrayGet, "int", 1), Op(3, "host.Tables.C3.Get", "int", 1),
            Op(4, "Add", "int", 2, 3));
        var alias = BindInts(combined);
        var other = Payload(array, new(2), new(4));
        var distinct = Store(schemas, quantities, keys, prices, other);
        var swapped = Store(schemas, other, keys, prices, quantities);
        var different = Bind(combined, schemas, distinct);
        var expectedPin = FrozenQuery.Create(combined, schemas, distinct.Index).Pin;
        var redirected = FrozenQuery.Create(combined, schemas, swapped.Index);
        Reject<InvalidDataException>(() => new FrozenQueryRunner(redirected, swapped, expectedPin));
        var count = BindInts(Reader(Op(1, "host.Tables.C0.Count", "int"), Op(2, "host.Tables.C1.Count", "int"),
            Op(3, "host.Tables.C2.Count", "int"), Op(4, "Add", "int", 1, 2), Op(5, "Add", "int", 4, 3)));
        var member = BindInts(Reader(Arg(1, "text"), Op(2, "host.Tables.C1.Contains", "bool", 1)));
        var lookup = BindInts(Reader(Arg(1), Op(2, MapGet, "int", 1)));
        var guarded = BindInts(Reader(Arg(1), Op(2, "host.Tables.C2.Contains", "bool", 1),
            Op(3, "Flag", "int", 2), Op(4, MapGet, "int", 1), Number(5, 42),
            new(6, Form.Select, "Select", "int", [3, 4, 5], [], [])));
        var gated = BindInts(Reader(Arg(1), Arg(2), Op(3, MapGet, "int", 2),
            Op(4, "Require", "int", 1, 3), Op(5, "FailureCode", "int", 4)));
        var observed = BindInts(Reader(Arg(1), Op(2, ArrayGet, "int", 1), Op(3, "FailureCode", "int", 2)));
        var recovery = Reader(Arg(1), Op(2, MapGet, "int", 1), Number(3, 19), Op(4, "Recover", "int", 2, 3));
        var recovered = BindInts(recovery);
        var local = Plan.Create([Arg(1), Op(2, MapGet, "int", 1)], 2);
        var caller = Plan.Create([Arg(1), Op(2, "call.Sales.ByKey", "int", 1), Number(3, 37),
            Op(4, "Recover", "int", 2, 3)], 4);
        var imported = BindInts(new([new(Entry, caller), new("Sales.ByKey", local)], [Entry]));
        var stale = FrozenQuery.Create(recovery, schemas, table.Index);
        Reject<InvalidDataException>(() => new FrozenQueryRunner(stale, table, approved.Pin));

        // The very same host name and exception type under an ordinary
        // public delegate must still escape Recover, including a rethrown miss.
        var ordinary = recovery.Link([Entry], [new(recovery.Analyze(Entry).Requirements.Single())])[Entry];
        var external = new EntryRunner(ordinary, (_, values) => lookup.RunChecked(values));
        var reserved = new ArgumentOutOfRangeException("host");
        var hostile = new EntryRunner(ordinary, (_, _) => throw reserved);
        foreach (bool guided in new[] { false, true })
        {
            Check(Invoke(indexed, guided, 0).Equals(14) && Invoke(alias, guided, 1).Equals(54) &&
                Invoke(count, guided).Equals(5), "ordinal and count");
            Check(Invoke(different, guided, 1).Equals(31), "same schema, distinct windows");
            Check(Invoke(gated, guided, 0, 8).Equals(4) && Invoke(gated, guided, 1, 8).Equals(3) &&
                Invoke(gated, guided, 1, 7).Equals(0), "contract before lookup");
            Reject<InvalidDataException>(() => Invoke(gated, guided, 0, 8L));
            Check(Invoke(member, guided, "yes").Equals(true) && Invoke(member, guided, "Yes").Equals(false), "set");
            Check(Invoke(guarded, guided, 7).Equals(91) && Invoke(guarded, guided, 8).Equals(42), "dormant map miss");
            Check(Invoke(imported, guided, 7).Equals(91) && Invoke(imported, guided, 8).Equals(37), "private helper");
            Check(Invoke(recovered, guided, 7).Equals(91) && Invoke(recovered, guided, 8).Equals(19), "map recovery");
            Check(Invoke(observed, guided, 1).Equals(0) && Invoke(observed, guided, 2).Equals(3), "array failure code");
            Check(ScalarRunner.Classify(Reject<ArgumentOutOfRangeException>(() => Invoke(indexed, guided, -1))) ==
                ScalarFailure.Bounds, "array bounds");
            Check(ScalarRunner.Classify(Reject<ArgumentOutOfRangeException>(() => Invoke(lookup, guided, 8))) ==
                ScalarFailure.Bounds, "map bounds");
            Reject<InvalidDataException>(() => Invoke(indexed, guided, 0L));
            Reject<InvalidDataException>(() => Invoke(indexed, guided));
            Reject<InvalidDataException>(() => Invoke(count, guided, 1));
            object RunHost(EntryRunner runner) => guided ? runner.Run([8]) : runner.RunChecked([8]);
            Check(ReferenceEquals(reserved, Reject<ArgumentOutOfRangeException>(() => RunHost(hostile))), "host authority");
            Reject<ArgumentOutOfRangeException>(() => RunHost(external));
        }
        Reject<OperationCanceledException>(() => indexed.Run([0], stop));
        Reject<OperationCanceledException>(() => indexed.RunChecked([0], stop));

        var step = Plan.Create([Arg(1), Arg(2), Op(3, ArrayGet, "int", 2), Op(4, "Add", "int", 1, 3),
            Number(5, 0), Op(6, "Truth", "bool", 5), Op(7, "IterationResult", "iteration.int", 6, 4)], 7);
        var loop = Plan.Create([Op(1, "host.Tables.C0.Count", "int"), Number(2, 0),
            Op(3, "Iterate.Sales.Step", "int", 1, 2)], 3);
        var sum = BindInts(new([new(Entry, loop), new("Sales.Step", step)], [Entry]));
        foreach (bool guided in new[] { false, true })
        {
            object Walk(IterationOptions options, CancellationToken token = default) =>
                guided ? sum.Run([], token, options) : sum.RunChecked([], token, options);
            Reject<IterationLimitException>(() => Walk(new(1)));
            using var cts = new CancellationTokenSource();
            Reject<OperationCanceledException>(() => Walk(new(2, e =>
            {
                if (e.Phase == IterationPhase.Visit) cts.Cancel();
            }), cts.Token));
            Check(Walk(new(2)).Equals(41), "loop and retry");
        }

        const string source = """
            namespace Pricing;
            public record Money { int cents; requires Valid; }
            private bool Valid(int cents){return cents>=0;}
            public record Price { Money amount; bytes code; lines tags; }
            public Price Build(int cents){return Price(Money(cents),Utf8("Q"),SplitLines("a"));}
            """;
        var producer = new GivePackage([new(source, "Pricing.gv")], recordEntries: ["Pricing.Build"]).Model;
        var price = FrozenShape.Record(producer, "Pricing.Build");
        FrozenRow Row(int cents) => price.Row(price.Field("amount").Row(cents), new byte[] { 65 }, new[] { "sale" });
        var byName = Schema.Map(FrozenShape.Scalar("text"), price);
        var rows = Store([byName], Payload(byName, new("good", Row(9)), new("bad", Row(-1))));
        const string result = "record.Receipt.cents.int.code.bytes.again.bytes.tags.lines@unit.Sales";
        var receipt = Plan.Create([
            Arg(1, "text"), Op(2, ArrayGet + ".amount.cents", "int", 1), Number(3, 0),
            Op(4, "AtLeast", "bool", 2, 3), Op(5, "Flag", "int", 4), Op(6, "Require", "int", 5, 2),
            Op(7, ArrayGet + ".code", "bytes", 1), Op(8, ArrayGet + ".tags", "lines", 1),
            Op(9, "Record", result, 6, 7, 7, 8)], 9);
        var publish = Bind(new([new(Entry, receipt)], [Entry], null, null, [new(Entry, ["text"], result)]),
            [byName], rows);
        foreach (bool guided in new[] { false, true })
        {
            PublishedRecord Get() => (PublishedRecord)Invoke(publish, guided, "good");
            var reply = Get();
            Check(reply.Type == "Receipt" && reply.Fields["cents"].Equals(9), "record path");
            ((byte[])reply.Fields["code"])[0] = 1;
            ((string[])reply.Fields["tags"])[0] = "changed";
            Check(reply.Fields["again"] is byte[] and [65] && Get().Fields["code"] is byte[] and [65] &&
                Get().Fields["tags"] is string[] and ["sale"], "independent exports");
            Reject<ContractException>(() => Invoke(publish, guided, "bad"));
            Reject<ArgumentOutOfRangeException>(() => Invoke(publish, guided, "missing"));
        }

        // Forged metadata in an unreachable definition is still inadmissible.
        foreach (var hidden in new[] { Op(2, "host.Other.Read", "int", 1), Op(2, "host.Tables.C00.Get", "int", 1),
            Op(2, ArrayGet, "bool", 1), Op(2, ArrayGet, "int", 1) with { Effect = Effect.Read } })
        {
            var invalid = new EntryPackage([get.Definitions[0], new("Sales.Hidden", Plan.Create([Arg(1), hidden], 2))], [Entry]);
            Reject<InvalidDataException>(() => FrozenQuery.Create(invalid, schemas, table.Index));
        }
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            if (!Invoke(indexed, (i & 2) != 0, i % 2).Equals(i % 2 == 0 ? 14 : 27)) throw new Exception("shared frames");
        });
        return checks;
    }
}
