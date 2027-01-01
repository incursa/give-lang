// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class SnapshotChecks
{
    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);

    private static Activity Op(int id, string name, string type, params int[] ids) =>
        new(id, Form.Apply, name, type, [.. ids], [], []);

    private static EntryRunner Runner(params Activity[] body)
    {
        var entry = new EntryPackage([new("Store.Test", Plan.Create([.. body], body.Length))], ["Store.Test"]);
        var loaded = EntryPackage.Read(entry.Write());
        return new(loaded.Link(["Store.Test"], [])["Store.Test"], (_, _) => throw new Exception("Unexpected host"));
    }

    private static CheckedWorkMeter Meter(long data, long output = long.MaxValue) =>
        new(new(long.MaxValue, long.MaxValue, data), output);

    // Count the actual backing arrays reachable from a set of live text
    // columns. No allocation counter, forced collection or timing threshold.
    // A view into a larger seed retains its whole array, once across aliases.
    private static long TextPayload(params object[] snapshots)
    {
        var buffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        void Add(ReadOnlyMemory<byte> memory)
        {
            if (memory.IsEmpty) return;
            if (!MemoryMarshal.TryGetArray(memory, out var data))
                throw new Exception("Column storage is no longer array-backed.");
            buffers.Add(data.Array!);
        }

        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (object snapshot in snapshots)
        {
            if (snapshot is byte[] raw) { Add(raw); continue; }
            Type type = snapshot.GetType();
            Add((ReadOnlyMemory<byte>)type.GetField("tail", flags)!.GetValue(snapshot)!);
            if (type.GetField("view", flags)!.GetValue(snapshot) is byte[] view) Add(view);
            foreach (var page in (IEnumerable)type.GetField("pages", flags)!.GetValue(snapshot)!)
            {
                var data = (ReadOnlyMemory<byte>)page.GetType().GetProperty("Data")!.GetValue(page)!;
                if (data.IsEmpty) throw new Exception("Expected a text page.");
                Add(data);
            }
        }
        return buffers.Sum(array => array.LongLength);
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name} at {checks + 1}");
        }

        (string Port, object First, object Other)[] rows =
        [
            ("bool", true, false), ("bit", new Bit(0), new Bit(1)),
            ("char", new Rune(0x1F4D0), new Rune(0x10FFFF)),
            ("sbyte", sbyte.MinValue, sbyte.MaxValue), ("byte", byte.MaxValue, byte.MinValue),
            ("short", short.MinValue, short.MaxValue), ("ushort", ushort.MaxValue, ushort.MinValue),
            ("int", int.MaxValue, int.MinValue), ("uint", uint.MinValue, uint.MaxValue),
            ("long", long.MinValue, long.MaxValue), ("ulong", ulong.MaxValue, ulong.MinValue),
            ("bytes", new byte[] { 0, 127, 255 }, Array.Empty<byte>()),
            ("text", "é\0📐", ""), ("lines", new[] { "ab", "", "📐" }, Array.Empty<string>())
        ];
        foreach (var (port, first, other) in rows)
        {
            // Branch from a nonempty seed, edit an old page or its tail, then
            // append to the original as well. A raw bytes operation sees both.
            Activity[] prefix = [Arg(1,"bytes"), Arg(2,port), Arg(3,"int"), Arg(4,port),
                Op(5,"ColumnAppend." + port,"bytes",1,2), Op(6,"Copy","bytes",5),
                Op(7,"ColumnSet." + port,"bytes",6,3,4)];
            var replace = Runner(prefix);
            var split = Runner([.. prefix, Op(8,"ColumnAppend." + port,"bytes",5,4),
                Op(9,"ConcatBytes","bytes",7,8)]);
            var read = Runner([.. prefix, Op(8,"ColumnGet." + port,port,7,3)]);
            var seed = Empty(port);
            for (int n = 0; n <= 65; n++)
            {
                if (n is 0 or 30 or 31 or 32 or 33 or 62 or 63 or 64 or 65)
                foreach (int at in new[] { 0, n / 2, n }.Distinct())
                {
                    object[] args = [seed, first, at, other];
                    long cost = 0;
                    void Debit(long amount) => cost += amount;
                    var original = Append(port, seed, first, Debit);
                    var changed = Set(port, original, at, other, Debit);
                    var exact = Meter(cost, changed.Length);
                    var result = (byte[])replace.RunChecked(args, default, null, exact);
                    Check(result.SequenceEqual(changed) && exact.Used.DataBytes == cost &&
                        exact.OutputUsed == changed.Length, $"Edited {port}/{n}/{at}");
                    Array.Clear(result);
                    Check(changed.SequenceEqual((byte[])replace.Run(args)), "Detached publication " + port);
                    var appended = Append(port, original, other);
                    Check(changed.Concat(appended).SequenceEqual((byte[])split.Run(args)), "Fork " + port);
                    var expected = Get(port, changed, at, Debit);
                    var readMeter = Meter(cost);
                    var actual = read.RunChecked(args, default, null, readMeter);
                    Check(System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(expected, actual)
                        && readMeter.Used.DataBytes == cost, "Read " + port);
                    Refuse<CheckedWorkLimitException>(() => read.RunChecked(args, default, null, Meter(cost - 1)));
                    Refuse<CheckedWorkLimitException>(() => replace.RunChecked(args, default, null,
                        Meter(long.MaxValue, changed.Length - 1)));
                }
                seed = Append(port, seed, first);
            }
            Refuse<ArgumentOutOfRangeException>(() => replace.Run([seed, first, 67, other]));
            Refuse<InvalidDataException>(() => replace.Run([seed[..^1], first, 0, other]));
        }

        // Also legal in a manually authored graph: a column as a bytes
        // element, a wrong second type, and consecutive writes up to the cap.
        var nested = Runner(Arg(1,"bytes"), Arg(2,"bytes"), Arg(3,"int"),
            Op(4,"ColumnAppend.int","bytes",1,3), Op(5,"ColumnAppend.bytes","bytes",2,4),
            Op(6,"ColumnGet.bytes","bytes",5,3));
        Check(((byte[])nested.Run([Empty("int"), Empty("bytes"), 0])).SequenceEqual(
            Append("int", Empty("int"), 0)), "Column inside a bytes element");
        // Bytes cells retain snapshots by reference across both the first
        // edit and later edits. Check the actual primitive used by both
        // runners, since comparing final byte strings cannot prove sharing.
        var primitive = typeof(ScalarRunner).GetMethod("Primitive",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var defaults = primitive.GetParameters().Skip(5).Select(p =>
            p.HasDefaultValue ? p.DefaultValue : throw new Exception($"Supply required parameter {p.Name}")).ToArray();
        object Apply(Activity activity, object x, object y, object? z = null) =>
            primitive.Invoke(null, [activity, x, y, z, null, .. defaults])!;
        MeasureTextPages();
        void MeasureTextPages()
        {
            // The same append, reset + write, and one-element live-prefix
            // rebuild as TrimBuffer. Inspect every pair of live revisions.
            var appendText = Op(3,"ColumnAppend.text","bytes",1,2);
            var setText = Op(4,"ColumnSet.text","bytes",1,2,3);
            var getText = Op(3,"ColumnGet.text","text",1,2);
            string line = new('x', 2048);
            var original = Apply(appendText, Empty("text"), "a");
            long first = TextPayload(original);
            long peak = first;
            for (int n = 1; n < 256; n++)
            {
                var next = Apply(appendText, original, line);
                peak = Math.Max(peak, TextPayload(original, next));
                original = next;
            }
            long full = TextPayload(original);
            Check(peak == full && full == first + 255 * (line.Length + 4), "Appends copied old pages");
            var reset = Apply(setText, original, 0, "b");
            long partial = TextPayload(reset);
            Check(TextPayload(original, reset) == full + 5 && partial == full - first + 5, "Reset copied the hidden cells");
            var trimmed = Apply(appendText, Empty("text"), Apply(getText, reset, 0));
            Check(TextPayload(trimmed) == first && TextPayload(original, trimmed) == full + first,
                "The live prefix retained an old page");
            Check(Apply(getText, original, 0).Equals("a") && Apply(getText, original, 255).Equals(line) &&
                Apply(getText, trimmed, 0).Equals("b"), "Snapshot contents changed");
            Console.WriteLine($"Text column bytes: full {full}, rewritten {partial}, trim {TextPayload(trimmed)}, " +
                $"peak keeping original {TextPayload(original, reset, trimmed)}, after trim with original {TextPayload(original, trimmed)}");
        }

        var put = Op(3,"ColumnAppend.bytes","bytes",1,2);
        var set = Op(4,"ColumnSet.bytes","bytes",1,2,3);
        var get = Op(3,"ColumnGet.bytes","bytes",1,2);
        var inner = Apply(Op(3,"ColumnAppend.int","bytes",1,2), Empty("int"), 17);
        var inner2 = Apply(Op(3,"ColumnAppend.int","bytes",1,2), inner, 21);
        var outer = Apply(put, Empty("bytes"), inner);
        var branch = Apply(set, outer, 0, inner2);
        Check(inner is not byte[] && ReferenceEquals(inner, Apply(get, outer, 0)) &&
            ReferenceEquals(inner2, Apply(get, branch, 0)), "Column lost its inner snapshot or changed an alias");
        var shared = Apply(put, outer, inner);
        Check(ReferenceEquals(inner, Apply(get, shared, 1)), "Second occurrence copied a column");

        // A raw observer still sees the canonical representation. Even a
        // deeply nested, directly authored value must not use the host stack.
        var deep = inner;
        byte[] emptyBytes = Empty("bytes");
        for (int i = 0; i < 4096; i++) deep = Apply(put, emptyBytes, deep);
        int depthBytes = (int)Apply(Op(2,"ByteCount","int",1), deep, 0);
        Check(depthBytes == 4096 * (emptyBytes.Length + 4) + 48 &&
            (int)Apply(Op(3,"ByteAt","int",1,2), deep, depthBytes - 4) == 17,
            "Deep child offsets changed");

        // Compare the full scan, payload and output debits to the ordinary
        // public byte codec, including replacement of an untrusted cell.
        Activity[] edits = [Arg(1,"bytes"), Arg(2,"bytes"), Arg(3,"int"), Arg(4,"int"),
            Op(5,"ColumnAppend.int","bytes",2,4), Op(6,"ColumnSet.bytes","bytes",1,3,5),
            Op(7,"ColumnAppend.bytes","bytes",6,5), Op(8,"ColumnSet.bytes","bytes",7,3,5)];
        var editRunner = Runner(edits);
        var select = Runner([.. edits, Op(9,"ColumnGet.bytes","bytes",8,3), Op(10,"ColumnGet.int","int",9,3)]);
        var seedBytes = Append("bytes", Append("bytes", emptyBytes, new byte[] { 1, 2 }), new byte[] { 3 });
        object[] nestedArgs = [seedBytes, Empty("int"), 0, 17];
        long debit = 0;
        void Watch(long amount) => debit += amount;
        var payload = Append("int", Empty("int"), 17, Watch);
        var replaced = Set("bytes", seedBytes, 0, payload, Watch);
        var nextBytes = Append("bytes", replaced, payload, Watch);
        var expectedBytes = Set("bytes", nextBytes, 0, payload, Watch);
        var runMeter = Meter(debit, expectedBytes.Length);
        var publication = (byte[])editRunner.RunChecked(nestedArgs, default, null, runMeter);
        Check(publication.SequenceEqual(expectedBytes) && runMeter.Used.DataBytes == debit &&
            runMeter.OutputUsed == expectedBytes.Length, "Nested publication or work debit changed");
        Array.Clear(publication);
        Check(((byte[])editRunner.Run(nestedArgs)).SequenceEqual(expectedBytes), "Publication escaped into stored cells");
        Refuse<CheckedWorkLimitException>(() => editRunner.RunChecked(nestedArgs, default, null, Meter(debit - 1)));
        Refuse<CheckedWorkLimitException>(() => editRunner.RunChecked(nestedArgs, default, null,
            Meter(debit, expectedBytes.Length - 1)));
        var expectedChild = (byte[])Get("bytes", expectedBytes, 0, Watch);
        var expectedItem = Get("int", expectedChild, 0, Watch);
        var exactRead = Meter(debit);
        Check(select.RunChecked(nestedArgs, default, null, exactRead).Equals(expectedItem) &&
            exactRead.Used.DataBytes == debit, "Nested read bypassed quota");
        Refuse<CheckedWorkLimitException>(() => select.RunChecked(nestedArgs, default, null, Meter(debit - 1)));
        Refuse<InvalidDataException>(() => select.Run([seedBytes[..^1], Empty("int"), 0, 17]));
        Refuse<ArgumentOutOfRangeException>(() => select.Run([seedBytes, Empty("int"), 2, 17]));
        var wrapped = Runner(Arg(1,"bytes"), Arg(2,"bytes"), Op(3,"ColumnAppend.bytes","bytes",1,2),
            Op(4,"ColumnAppend.bytes","bytes",1,3));
        int room = TextConstants.MaxBodyBytes - 2 * (emptyBytes.Length + sizeof(int));
        Check(((byte[])wrapped.Run([emptyBytes, new byte[room]])).Length == TextConstants.MaxBodyBytes, "Nested size limit");
        Refuse<InvalidDataException>(() => wrapped.Run([emptyBytes, new byte[room + 1]]));
        var wrong = Runner(Arg(1,"bytes"), Arg(2,"int"), Op(3,"ColumnAppend.int","bytes",1,2),
            Op(4,"ColumnCount.uint","int",3));
        var wrongMeter = Meter(44 + 48 + 48);
        Refuse<InvalidDataException>(() => wrong.RunChecked([Empty("int"), 1], default, null, wrongMeter));
        Check(wrongMeter.Used.DataBytes == 140, "Wrong port debit");
        var twice = Runner(Arg(1,"bytes"), Arg(2,"bytes"), Arg(3,"bytes"),
            Op(4,"ColumnAppend.bytes","bytes",1,2), Op(5,"ColumnAppend.bytes","bytes",4,3));
        var large = new byte[TextConstants.MaxBodyBytes - 52];
        Check(((byte[])twice.Run([Empty("bytes"), large, Array.Empty<byte>()])).Length ==
            TextConstants.MaxBodyBytes, "Exact limit");
        Refuse<InvalidDataException>(() => twice.Run([Empty("bytes"), large, new byte[1]]));

        // A byte consumer may see an encoded column without knowing its type.
        var readOffset = Runner(Arg(1,"bytes"), Arg(2,"int"), Arg(3,"int"),
            Op(4,"ColumnAppend.int","bytes",1,2), Op(5,"ByteAt","int",4,3),
            Op(6,"ByteCount","int",4), Op(7,"Add","int",5,6));
        byte[] encoded = Append("int", Empty("int"), 123);
        for (int index = 0; index < encoded.Length; index++)
            Check((int)readOffset.Run([Empty("int"), 123, index]) == encoded[index] + encoded.Length,
                "Canonical byte view at " + index);

        var plan = new ScalarPlan(Plan.Create([Arg(1,"bytes"),
            new(2,Form.Constant,"Const","int",[],[],[],Literal:17),
            Op(3,"ColumnAppend.int","bytes",1,2), Op(4,"ColumnAppend.int","bytes",3,2)], 4));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        var blank = Empty("int");
        var pair = Append("int", Append("int", blank, 17), 17);
        Check(pair.SequenceEqual((byte[])ScalarRunner.Run(scalar, blank)) &&
              pair.SequenceEqual((byte[])ScalarRunner.RunChecked(scalar, blank)), "Scalar output");
        Check(ScalarRunner.TraceChecked(scalar, blank).Events.TakeLast(2).Select(e => e.Value)
            .SequenceEqual(["48 bytes", "52 bytes"]), "Scalar column preview");
        Console.WriteLine($"PASS {checks} column snapshot checks");
    }
}
