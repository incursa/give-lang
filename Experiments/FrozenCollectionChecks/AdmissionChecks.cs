// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

public static class AdmissionChecks
{
    private const string Entry = "Reader.Run";
    private static readonly Schema Flags = Schema.Array(FrozenShape.Scalar("bool"));

    // Repack slice mutations under correct outer digests. Equal bytes at
    // different offsets are separate windows. The first slot is also aliased.
    private static (FrozenQuery Query, FrozenTable Table) Pack(params byte[][] parts)
    {
        var data = parts.SelectMany(p => p).ToArray();
        FrozenBlob blob = new(data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
        var slots = new FrozenBinding[parts.Length + 1];
        int at = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            slots[i] = new(blob, Flags.TypeId, at, parts[i].Length);
            at += parts[i].Length;
        }
        slots[^1] = slots[0];
        using var frame = new MemoryStream();
        var index = FrozenTable.Create(frame, slots, _ => new MemoryStream(data, false), new());
        frame.Position = 0;
        var package = new EntryPackage([new(Entry, Plan.Create([Arg(1)], 1))], [Entry]);
        var query = FrozenQuery.Create(package, [.. Enumerable.Repeat(Flags, slots.Length)], index);
        return (query, FrozenTable.Load(frame, index.Pin, new()));
    }

    private static byte[] Window(int count)
    {
        var bytes = new byte[44 + count];
        "GIVECOL1"u8.CopyTo(bytes);
        Convert.FromHexString(Flags.TypeId).CopyTo(bytes, 8);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), count);
        return bytes;
    }

    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);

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
            throw new Exception($"Expected {typeof(T).Name} at admission check {checks + 1}");
        }
        void Refused(Action action, string resource, long required)
        {
            var e = Reject<FrozenTableLimitException>(action);
            Check(e.Resource == resource && e.Required == required && e.Limit == required - 1, resource);
        }

        var (query, table) = Pack(Window(2), Window(2), Window(0));
        const int count = 4, bytes = 3 * 44 + count;
        var exact = new FrozenCollectionLimits(2, 46) { TotalCount = count, TotalBytes = bytes };
        var result = query.Open(table, query.Pin, exact);
        Check(result.Length == 4 && ReferenceEquals(result[0], result[3]) &&
            !ReferenceEquals(result[0], result[1]) && result[2].Count == 0, "alias accounting");
        Refused(() => query.Open(table, query.Pin, exact with { TotalCount = count - 1 }), "TotalCount", count);
        Refused(() => query.Open(table, query.Pin, exact with { TotalBytes = bytes - 1 }), "TotalBytes", bytes);
        Refused(() => query.Open(table, query.Pin, exact with { Count = 1 }), "Count", 2);
        Refused(() => query.Open(table, query.Pin, exact with { Bytes = 45 }), "Bytes", 46);
        foreach (var invalid in new[] { exact with { TotalBytes = -1 }, exact with { TotalCount = -1 } })
            Reject<ArgumentOutOfRangeException>(() => query.Open(table, query.Pin, invalid));
        var canceled = new CancellationToken(true);
        Reject<OperationCanceledException>(() => query.Open(table, query.Pin, exact, canceled));
        Reject<OperationCanceledException>(() => new FrozenQueryRunner(query, table, query.Pin, exact, canceled, 0));

        // Invalid bodies do not run ahead of budget checks. Conversely, the
        // last header must be checked even under a zero or inadequate budget.
        var corrupt = Window(2);
        corrupt[^1] = 2;
        var (bad, damaged) = Pack(corrupt, Window(2), Window(0));
        var shortBytes = exact with { TotalBytes = bytes - 1 };
        Refused(() => new FrozenQueryRunner(bad, damaged, bad.Pin, shortBytes, default), "TotalBytes", bytes);
        Refused(() => bad.Open(damaged, bad.Pin, exact with { TotalCount = 3 }), "TotalCount", count);
        Reject<InvalidDataException>(() => bad.Validate(damaged, bad.Pin));
        Reject<InvalidDataException>(() => bad.Open(damaged, bad.Pin, exact));
        Reject<InvalidDataException>(() => bad.Open(damaged, query.Pin, shortBytes));
        Reject<ArgumentOutOfRangeException>(() => new FrozenQueryRunner(bad, damaged, bad.Pin, shortBytes, default, -1));
        foreach (int offset in new[] { 0, 8, 40 })
        {
            var header = Window(0);
            header[offset] ^= 1;
            var (invalid, data) = Pack(Window(2), Window(2), header);
            Reject<InvalidDataException>(() => invalid.Open(data, invalid.Pin, shortBytes));
            Reject<InvalidDataException>(() => invalid.Open(data, invalid.Pin, new(Count: 0)));
            Reject<InvalidDataException>(() => FrozenCollection.Open(data, 2, invalid.References[2], Flags));
        }

        // Slightly over two MiB of one-byte flags exceed the default row
        // policy. Structural validation still accepts every field.
        var defaults = new FrozenCollectionLimits();
        Check(defaults.TotalCount == 2 << 20 && defaults.TotalBytes == 32 << 20, "default policy");
        var full = Window(1 << 20);
        var (large, resident) = Pack(full, full, Window(1));
        Refused(() => large.Open(resident, large.Pin), "TotalCount", (2 << 20) + 1);
        large.Validate(resident, large.Pin);
        // The outer call and its nested lookup share a per-invocation
        // allowance. A miss still costs one dispatch, recovery may cost another.
        var number = FrozenShape.Scalar("int");
        var map = Schema.Map(number, number);
        using var frame = new MemoryStream();
        var index = FrozenCollection.Create(frame, map, [new(7, 20)]);
        frame.Position = 0;
        var prices = FrozenTable.Load(frame, index.Pin, new());
        const string lookup = "host.Tables.C0.Get", size = "host.Tables.C0.Count";
        var byKey = Plan.Create([Arg(1), Op(2, lookup, "int", 1), Op(3, "Add", "int", 2, 2)], 3);
        var root = Plan.Create([Arg(1), Arg(2), Op(3, "call.Reader.Price", "int", 2),
            Op(4, size, "int"), Op(5, "Recover", "int", 3, 4),
            new(6, Form.Select, "Select", "int", [1, 5, 2], [], [])], 6);
        var package = new EntryPackage([new(Entry, root), new("Reader.Price", byKey)], [Entry]);
        FrozenQuery Seal(EntryPackage program) => FrozenQuery.Create(program, [map], index);
        var read = Seal(package);
        FrozenQueryRunner Bind(FrozenQuery model, int limit) => new(model, prices, model.Pin, null, default, limit);
        var none = Bind(read, 0);
        var one = Bind(read, 1);
        var two = Bind(read, 2);
        var three = Bind(read, 3);
        var step = Plan.Create([Arg(1), Arg(2), Op(3, size, "int"), Op(4, "Add", "int", 1, 3),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(6, "Truth", "bool", 5),
            Op(7, "IterationResult", "iteration.int", 6, 4)], 7);
        var loop = Plan.Create([Arg(1), new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            Op(3, "Iterate.Reader.Step", "int", 1, 2), Op(4, "Recover", "int", 3, 2)], 4);
        var walk = Bind(Seal(new([new(Entry, loop), new("Reader.Step", step)], [Entry])), 2);

        var requirements = package.Analyze(Entry).Requirements;
        var link = package.Link([Entry], [.. requirements.Select(r => new HostBinding(r))])[Entry];
        var outside = new ArgumentOutOfRangeException("ordinary host");
        var host = new EntryRunner(link, (_, _) => throw outside, null, 65536, callLimit: 3);
        foreach (bool guided in new[] { false, true })
        {
            int Run(FrozenQueryRunner runner, int key, int selected = 1) => (int)(guided
                ? runner.Run([selected, key]) : runner.RunChecked([selected, key]));
            Check(Run(none, 8, 0) == 8, "unselected call");
            Reject<EntryCallLimitException>(() => Run(none, 7));
            Reject<EntryCallLimitException>(() => Run(one, 7));
            Check(Run(two, 7) == 40, "shared lookup");
            Reject<EntryCallLimitException>(() => Run(two, 8));
            Check(Run(three, 8) == 1 && Run(two, 7) == 40, "charged miss, recovery and retry");
            Check(ReferenceEquals(outside, Reject<ArgumentOutOfRangeException>(() =>
            {
                if (guided) host.Run([1, 8]); else host.RunChecked([1, 8]);
            })), "ordinary host failure escaped recovery");

            int Walk(int visits, CancellationToken token = default, IterationOptions? options = null) =>
                (int)(guided ? walk.Run([visits], token, options) : walk.RunChecked([visits], token, options));
            Reject<EntryCallLimitException>(() => Walk(3));
            using var stop = new CancellationTokenSource();
            Reject<OperationCanceledException>(() => Walk(3, stop.Token, new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit && e.Visits == 2) stop.Cancel();
            })));
            Check(Walk(2) == 2 && Walk(2) == 2, "new quota per request");
        }
        return checks;
    }
}
