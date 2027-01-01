// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

/// <summary>Independent admission, lazy lookup and observation tests with small, hand-built tables.</summary>
public static class BoundaryChecks
{
    private const string Entry = "Test.Read";
    private const string Get = "host.Tables.C0.Get";
    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Zero(int id) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: 0);
    private static EntryPackage Reader(params Activity[] steps) =>
        new([new(Entry, Plan.Create([.. steps], steps.Length))], [Entry]);

    private static byte[] Payload(Schema schema, params FrozenItem[] items)
    {
        using var stream = new MemoryStream();
        var index = FrozenCollection.Create(stream, schema, items);
        stream.Position = 0;
        var window = FrozenTable.Load(stream, index.Pin, new()).Resolve(0, index.ReferenceAt(0));
        var bytes = new byte[window.Count];
        window.CopyTo(bytes);
        return bytes;
    }

    private static FrozenTable Pack(byte[] data, params (Schema Type, int Start, int Size)[] windows)
    {
        var blob = new FrozenBlob(data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
        var bindings = windows.Select(w => new FrozenBinding(blob, w.Type.TypeId, w.Start, w.Size)).ToArray();
        using var frame = new MemoryStream();
        var index = FrozenTable.Create(frame, bindings, _ => new MemoryStream(data, false), new());
        frame.Position = 0;
        return FrozenTable.Load(frame, index.Pin, new());
    }

    private static FrozenQueryRunner Bind(EntryPackage package, Schema schema, byte[] payload)
    {
        var table = Pack(payload, (schema, 0, payload.Length));
        var trusted = FrozenQuery.Create(package, [schema], table.Index);
        var restored = FrozenQuery.Read(trusted.Write(), table.Index);
        return new(restored, table, trusted.Pin);
    }

    public static int Run()
    {
        int checks = 0;
        void Assert(bool ok, string label)
        {
            if (!ok) throw new Exception($"Boundary mismatch: {label}");
            checks++;
        }
        T Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T error) { checks++; return error; }
            throw new Exception($"Expected {typeof(T).Name} at boundary check {checks + 1}");
        }
        var integer = FrozenShape.Scalar("int");
        var array = Schema.Array(integer);
        var a = Payload(array, new(11), new(22));
        var b = Payload(array, new FrozenItem(33));
        var unused = Reader(Arg(1));

        // One blob, two disjoint windows, many aliases in reverse order.
        // Charge logical references to transfer policy, each distinct window
        // to collection policy. A subwindow is never an alias.
        byte[] packed = [.. a, .. b];
        (Schema Type, int Start, int Size)[] slots = [.. Enumerable.Repeat((array, a.Length, b.Length), 32),
            (array, 0, a.Length)];
        var table = Pack(packed, slots);
        ImmutableArray<Schema> schemas = [.. Enumerable.Repeat(array, slots.Length)];
        var declared = Plan.Create([Arg(1), Op(2, "host.Tables.C32.Get", "int", 1)], 2);
        var root = Plan.Create([Arg(1), Op(2, Get, "int", 1)], 1);
        var dependency = new EntryPackage([new(Entry, root), new("Test.Unused", declared)], [Entry]);
        var model = FrozenQuery.Create(dependency, schemas, table.Index);
        var windows = model.Open(table, model.Pin, new(2, a.Length));
        Assert(windows.Take(32).All(w => ReferenceEquals(windows[0], w)) && !ReferenceEquals(windows[0], windows[^1]) &&
            windows[^1].Count == 2 && windows[0].Count == 1, "alias grouping");
        Assert(table.Index.StoredBytes == packed.Length && table.Index.ReferencedBytes == 32 * b.Length + a.Length,
            "logical reference charge");
        var passive = new FrozenQueryRunner(model, table, model.Pin);
        Assert(passive.Run([-9]).Equals(-9) && passive.RunChecked([-9]).Equals(-9), "dormant invalid index");
        foreach (var limit in new[] { new FrozenCollectionLimits(1), new FrozenCollectionLimits(Bytes: a.Length - 1) })
            Throws<FrozenTableLimitException>(() => new FrozenQueryRunner(model, table, model.Pin, limit, default));
        FrozenBlob blob = new(packed.Length, Convert.ToHexStringLower(SHA256.HashData(packed)));
        var bindings = slots.Select(w => new FrozenBinding(blob, w.Type.TypeId, w.Start, w.Size)).ToArray();
        var over = Throws<FrozenTableLimitException>(() => FrozenIndex.Describe(bindings,
            new(ReferencedBytes: table.Index.ReferencedBytes - 1)));
        Assert(over.Required == table.Index.ReferencedBytes, "reference budget before opening");
        foreach (var attack in new[]
        {
            (array, 0, packed.Length), (array, 1, a.Length), (array, a.Length - 1, b.Length),
            (array, a.Length, b.Length - 1), (Schema.Array(FrozenShape.Scalar("uint")), a.Length, b.Length)
        })
        {
            var conflict = Pack(packed, [.. slots, attack]);
            Throws<InvalidDataException>(() => FrozenQuery.Create(unused, [.. schemas, attack.Item1], conflict.Index));
        }
        // Rebinding the same body to a larger slot vector changes approval.
        var expanded = Pack(packed, [.. slots, slots[0]]);
        var growth = FrozenQuery.Create(dependency, [.. schemas, array], expanded.Index);
        Throws<InvalidDataException>(() => new FrozenQueryRunner(growth, expanded, model.Pin));
        Throws<InvalidDataException>(() => FrozenQuery.Read(model.Write(), expanded.Index));
        foreach (string name in new[] { "host.Tables.C00.Get", "host.Tables.C4294967296.Get",
            "host.Tables.C33.Get", "host.Tables.C0.get", "host.Tables.C0.Get.Count", "host.Tables.C0x0.Get" })
        {
            var hidden = Plan.Create([Arg(1), Op(2, name, "int", 1)], 2);
            var denied = new EntryPackage([new(Entry, root), new("Test.Hidden", hidden)], [Entry]);
            Throws<InvalidDataException>(() => FrozenQuery.Create(denied, schemas, table.Index));
        }

        var text = FrozenShape.Scalar("text");
        var map = Schema.Map(text, integer);
        var empty = Payload(map);
        var miss = Bind(Reader(Arg(1, "text"), Op(2, Get, "int", 1)), map, empty);
        var contains = Bind(Reader(Arg(1, "text"), Op(2, "host.Tables.C0.Contains", "bool", 1)), map, empty);
        // The runtime counts UTF-16 units. The key encoding counts UTF-8 bytes
        // (plus four bytes per line). Only a well-formed out-of-format key is absent.
        string large = new('界', TextConstants.MaxBodyBytes / 3 + 1);
        string exact = large[..^1] + "x";
        var cap = Bind(Reader(Arg(1, "text"), Op(2, Get, "int", 1)), map, Payload(map, new FrozenItem(exact, 57)));
        var lineMap = Schema.Map(FrozenShape.Scalar("lines"), integer);
        var lineData = Payload(lineMap, new FrozenItem(new[] { "a", "b" }, 8));
        var lineTable = Pack(lineData, (lineMap, 0, lineData.Length));
        var lineIndex = FrozenCollection.Open(lineTable, 0, lineTable.Index.ReferenceAt(0), lineMap);
        string[] longLines = [new string('a', TextConstants.MaxBodyBytes - 3)];
        Throws<InvalidDataException>(() => Payload(map, new FrozenItem(large, 1)));
        Throws<InvalidDataException>(() => Payload(lineMap, new FrozenItem(longLines, 1)));
        Throws<InvalidDataException>(() => lineIndex.Contains(large));
        Throws<InvalidDataException>(() => lineIndex.Contains(new[] { large, "\ud800" }));
        Throws<InvalidDataException>(() => lineIndex.Contains(new[] { large, null! }));
        Throws<InvalidDataException>(() => lineIndex.Contains(new[] { new string('a', TextConstants.MaxBodyBytes), "x" }));
        Assert(!lineIndex.Contains(longLines) && !lineIndex.TryGet(longLines, out _), "line framing miss");
        var lineLookup = Bind(Reader(Arg(1, "lines"), Op(2, Get, "int", 1)), lineMap, lineData);
        var lineMember = Bind(Reader(Arg(1, "lines"), Op(2, "host.Tables.C0.Contains", "bool", 1)), lineMap, lineData);

        // Exact scalar paths, exact Unicode, and independent copies on every
        // read. Build the nested shape from a checked model without a compiler.
        static FrozenShape Shape(string owner, string width)
        {
            string build = owner + ".Build";
            string leaf = $"Detail.raw.bytes.labels.lines.n.{width}";
            string outer = $"record.Row.detail.({leaf})@unit.{owner}";
            var maker = Plan.Create([Arg(1, "bytes"), Arg(2, "lines"), Arg(3, width),
                Op(4, "Record", $"record.{leaf}@unit.{owner}", 1, 2, 3), Op(5, "Record", outer, 4)], 5);
            return FrozenShape.Record(new([new(build, maker)], [build], null, null,
                [new(build, ["bytes", "lines", width], outer)]), build);
        }
        var shape = Shape("Shop", "int");
        var typed = Schema.Map(text, shape);
        const string composed = "\u00c5", decomposed = "A\u030a";
        FrozenRow Row(int n) => shape.Row(shape.Field("detail").Row(new byte[] { 0, 255 },
            new[] { "", composed, decomposed, "a\0b" }, n));
        var rows = Payload(typed, new(composed, Row(99)), new(decomposed, Row(10)));
        var records = Pack(rows, (typed, 0, rows.Length));
        const string prefix = Get + ".detail.";
        EntryPackage Field(string name, string port) => Reader(Arg(1, "text"), Op(2, prefix + name, port, 1));
        var project = Field("n", "int");
        var original = FrozenQuery.Create(project, [typed], records.Index);
        string wire = Encoding.UTF8.GetString(original.Write());
        var noncanonical = Encoding.UTF8.GetBytes(wire.Replace("host.Tables.", @"host.\u0054ables."));
        Assert(!original.Write().SequenceEqual(noncanonical), "escaped operation name fixture");
        Throws<InvalidDataException>(() => FrozenQuery.Read(noncanonical, records.Index));
        Throws<InvalidDataException>(() => FrozenQuery.Create(Field("n", "uint"), [typed], records.Index));
        foreach (var changed in new[] { Shape("Elsewhere", "int"), Shape("Shop", "long") })
        {
            var replacement = Schema.Map(text, changed);
            Throws<InvalidDataException>(() => FrozenQuery.Create(project, [replacement], records.Index));
            Throws<InvalidDataException>(() => Payload(replacement, new FrozenItem("key", Row(1))));
        }
        // A valid outer binding and retagged header cannot widen a physical int.
        var wide = Schema.Map(text, Shape("Shop", "long"));
        byte[] forged = Payload(typed, new FrozenItem("x", Row(7)));
        Convert.FromHexString(wide.TypeId).CopyTo(forged, 8);
        Throws<InvalidDataException>(() => Bind(unused, wide, forged));
        var price = Bind(project, typed, rows);
        var raw = Bind(Field("raw", "bytes"), typed, rows);
        var labels = Bind(Field("labels", "lines"), typed, rows);

        // An observed bounds failure in a loop is a value. The same exception
        // from an observer or ordinary host is a boundary failure.
        const string nameStep = "Test.Step";
        var step = Plan.Create([Arg(1), Arg(2), Op(3, Get, "int", 2), Op(4, "Add", "int", 1, 3),
            Zero(5), Op(6, "Truth", "bool", 5), Op(7, "IterationResult", "iteration.int", 6, 4)], 7);
        var walk = Plan.Create([Arg(1), Zero(2), Op(3, "Iterate." + nameStep, "int", 1, 2),
            Op(4, "FailureCode", "int", 3), Op(5, "Recover", "int", 3, 4)], 5);
        var loop = new EntryPackage([new(Entry, walk), new(nameStep, step)], [Entry]);
        var scan = Bind(loop, array, a);
        var link = loop.Link([Entry], [new(loop.Analyze(Entry).Requirements.Single())])[Entry];
        var outside = new ArgumentOutOfRangeException("observer");
        var external = new EntryRunner(link, (_, _) => throw outside);
        foreach (bool guided in new[] { false, true })
        {
            object Eval(FrozenQueryRunner runner, params object[] input) => guided ? runner.Run(input) : runner.RunChecked(input);
            Assert(Eval(price, composed).Equals(99) && Eval(price, decomposed).Equals(10), "no normalization");
            ((byte[])Eval(raw, composed))[0] = 1;
            ((string[])Eval(labels, composed))[2] = "mutation";
            Assert(Eval(raw, composed) is byte[] and [0, 255] &&
                Eval(labels, composed) is string[] and ["", composed, decomposed, "a\0b"], "detached nested leaves");
            var events = new List<IterationEvent>();
            int Visit(int count, int quota, Action<IterationEvent>? watch = null, CancellationToken token = default)
            {
                events.Clear();
                var options = new IterationOptions(quota, e => { events.Add(e); watch?.Invoke(e); });
                return (int)(guided ? scan.Run([count], token, options) : scan.RunChecked([count], token, options));
            }
            void Trace(int count, int visits)
            {
                List<IterationEvent> expected = [new(nameStep, IterationPhase.Open, 0, count)];
                for (int i = 1; i <= visits; i++) expected.Add(new(nameStep, IterationPhase.Visit, i, count));
                expected.Add(new(nameStep, IterationPhase.Close, visits, count));
                Assert(events.SequenceEqual(expected), $"iteration trace: {string.Join(",", events)}");
            }
            Assert(Visit(0, 0) == 0, "empty");
            Trace(0, 0);
            Assert(Visit(4, 3) == 3, "bounds on third visit");
            Trace(4, 3);
            Throws<IterationLimitException>(() => Visit(4, 2));
            Trace(4, 2);
            using var stop = new CancellationTokenSource();
            Throws<OperationCanceledException>(() => Visit(2, 2, e =>
            {
                if (e.Visits == 1) stop.Cancel();
            }, stop.Token));
            Trace(2, 1);
            Assert(ReferenceEquals(outside, Throws<ArgumentOutOfRangeException>(() =>
                Visit(2, 2, e => { if (e.Phase == IterationPhase.Visit) throw outside; }))), "observer failure");
            Trace(2, 1);
            Assert(ReferenceEquals(outside, Throws<ArgumentOutOfRangeException>(() =>
            {
                if (guided) external.Run([1]); else external.RunChecked([1]);
            })), "host failure");
            Assert(Visit(2, 2) == 33, "fresh session after failed visits");
            Trace(2, 2);

            Assert(Eval(cap, exact).Equals(57), "exact UTF-8 ceiling");
            Throws<ArgumentOutOfRangeException>(() => Eval(cap, exact + "x"));
            foreach (string key in new[] { "absent", large })
            {
                Assert(Eval(contains, key).Equals(false), "text miss");
                Throws<ArgumentOutOfRangeException>(() => Eval(miss, key));
            }
            Assert(Eval(lineMember, (object)longLines).Equals(false), "lines miss");
            Throws<ArgumentOutOfRangeException>(() => Eval(lineLookup, (object)longLines));
            Throws<InvalidDataException>(() => Eval(miss, large + "\ud800"));
            Throws<InvalidDataException>(() => Eval(miss, new string('a', TextConstants.MaxBodyBytes + 1)));
        }
        return checks;
    }
}
