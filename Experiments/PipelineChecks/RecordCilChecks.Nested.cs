// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static partial class RecordCilChecks
{
    private delegate int NumericRun(long[] input, out long value);

    private static void NestedColumns()
    {
        const string shelves = """
            private record Bag { int[] items; }
            private const Bag[] Bags = Append(Append(Bag[](),Bag(Append(int[](),7))),
                Bag(Append(Append(int[](),8),9)));
            """;
        var inventory = new Kernel(Compile(shelves + """
            public record Line { int count; int total; }
            public record Report { int selected; Line line; }
            public Report main(int n) {
                var items = Bags[n].items;
                var total = 0;
                for (var i = 0; i < Count(items); i++) { total += items[i]; }
                return Report(n,Line(Count(items),total));
            }
            """));
        foreach (int n in new[] { 0, 1, 2, 0, -1, int.MaxValue, int.MinValue })
        {
            bool valid = n is 0 or 1;
            inventory.Check(n, valid ? 0 : 3, valid ? Record("Report", ("selected", n),
                ("line", Record("Line", ("count", n + 1), ("total", n == 0 ? 7 : 17)))) : null);
        }
        if (inventory.Run.Module.Assembly.GetExportedTypes().Select(t => t.Name).Order().ToArray()
                is not ["Line", "Records", "Report"] ||
            FixedEditCilChecks.Decode(inventory.Run.GetMethodBody()!.GetILAsByteArray()!).Any(op =>
                op == OpCodes.Newarr || op == OpCodes.Box || op == OpCodes.Call || op == OpCodes.Callvirt))
            throw new Exception("Expected private nested columns and direct CIL reads.");

        // Different lengths in sibling rows, then a captured column
        // selected on each outer visit and consumed by the inner loop.
        var total = new Kernel(Compile("""
            private record Box { int[] items; int label; }
            public record Answer { int count; int sum; }
            public Answer main(int n) {
                var a = Append(int[](),n);
                var b = Append(a,n+1);
                var boxes = Append(Append(Box[](),Box(a,3)),Box(b,4));
                var sum = 0;
                for (var i = 0; i < Count(boxes); i++) {
                    var box = boxes[i];
                    for (var j = 0; j < Count(box.items); j++) { sum += box.items[j]; }
                }
                return Answer(Count(boxes),sum);
            }
            """));
        foreach (int n in new[] { -3, 0, 1, 123, int.MaxValue, int.MinValue, 4 })
        {
            bool overflow = n is int.MaxValue or int.MinValue;
            total.Check(n, overflow ? 1 : 0, overflow ? null :
                Record("Answer", ("count", 2), ("sum", 3 * n + 1)));
        }

        // The replacement changes only one child. Read both versions,
        // through a conditional and directly, including an empty child.
        var versions = new Kernel(Compile(shelves + """
            public record Snapshot { int old; int count; int last; }
            public Snapshot main(int n) {
                var next = ReplaceAt(Bags,n,Bag(int[]()));
                var rows = if (n == 1) { next } else { Bags };
                var items = rows[1].items;
                return Snapshot(Bags[1].items[1],Count(items),
                    if (Count(items) == 0) { 0 } else { items[^1] });
            }
            """));
        versions.Check(0, 0, Record("Snapshot", ("old", 9), ("count", 2), ("last", 9)));
        versions.Check(1, 0, Record("Snapshot", ("old", 9), ("count", 0), ("last", 0)));
        versions.Check(2, 0);

        // A hand-authored model can nest byte columns independently of
        // source spelling. Reopen the model before invoking the scalar ABI.
        foreach (int depth in new[] { 1, 2, 5, 12, 24 })
        {
            var steps = new List<Activity> { Argument(), Data(2, OwnedColumn.Empty("int")),
                new(3, Form.Apply, "ColumnAppend.int", "bytes", [2,1], [], []),
                Data(4, OwnedColumn.Empty("bytes")), Number(5,0) };
            int id = 3;
            for (int i = 0; i < depth; i++)
            {
                steps.Add(new(steps.Count + 1, Form.Apply, "ColumnAppend.bytes", "bytes", [4,id], [], []));
                id = steps.Count;
            }
            for (int i = 0; i < depth; i++)
            {
                steps.Add(new(steps.Count + 1, Form.Apply, "ColumnGet.bytes", "bytes", [id,5], [], []));
                id = steps.Count;
            }
            steps.Add(new(id + 1, Form.Apply, "ColumnGet.int", "int", [id,5], [], []));
            var plan = new ScalarPlan(Plan.Create([.. steps], steps.Count));
            CheckNumeric(plan, (3,0,3), (int.MinValue,0,int.MinValue), (int.MaxValue,0,int.MaxValue));
        }

        // Only a selected child must be a valid integer column. The parent
        // stores opaque bytes. A bad outer extent faults before a row lookup.
        byte[] data = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"),
            OwnedColumn.Append("int", OwnedColumn.Empty("int"), 45));
        data = OwnedColumn.Append("bytes", data, new byte[] { 255 });
        ScalarPlan Select(byte[] bytes) => new(Plan.Create([
            Argument(), Data(2, bytes),
            new(3, Form.Apply, "ColumnGet.bytes", "bytes", [2,1], [], []),
            Number(4,0), new(5, Form.Apply, "ColumnGet.int", "int", [3,4], [], [])
        ], 5));
        CheckNumeric(Select(data), (0,0,45), (1,5,0), (-1,3,0), (2,3,0));
        CheckNumeric(Select(data[..^1]), (0,5,0), (-1,5,0));

        // A failed index wins over malformed storage. A completed
        // replacement must preserve the untouched row and the snapshot.
        CheckNumeric(new ScalarPlan(Plan.Create([
            Argument(), Data(2, [255]), Number(3, 1),
            new(4, Form.Apply, "Div", "int", [3,1], [], []),
            new(5, Form.Apply, "ColumnGet.bytes", "bytes", [2,4], [], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [5], [], [])
        ], 6)), (0,2,0), (1,5,0));
        var replace = new ScalarPlan(Plan.Create([
            Argument(), Data(2, data), Data(3, OwnedColumn.Empty("int")), Number(4, 0),
            new(5, Form.Apply, "ColumnSet.bytes", "bytes", [2,1,3], [], []),
            new(6, Form.Apply, "ColumnGet.bytes", "bytes", [5,4], [], []),
            new(7, Form.Apply, "ColumnCount.int", "int", [6], [], []),
            new(8, Form.Apply, "ColumnGet.bytes", "bytes", [2,4], [], []),
            new(9, Form.Apply, "ColumnGet.int", "int", [8,4], [], []),
            new(10, Form.Apply, "Add", "int", [7,9], [], [])
        ], 10));
        CheckNumeric(replace, (1,0,46), (0,0,45), (-1,3,0), (2,3,0));
        Reject(() => NumericWasm.Emit(replace));

        // A bytes row pays for a four-byte size plus the entire payload.
        // Reuse the same literal twice so its serialized extent, independent
        // of physical sharing, crosses the limit by exactly two bytes.
        int half = (TextConstants.MaxBodyBytes - OwnedColumn.Empty("bytes").Length) / 2 - sizeof(int);
        foreach (int size in new[] { half - 1, half, half + 1 })
        {
            var extent = new ScalarPlan(Plan.Create([
                Argument(), Data(2, OwnedColumn.Empty("bytes")), Data(3, new byte[size]),
                new(4, Form.Apply, "ColumnAppend.bytes", "bytes", [2,3], [], []),
                new(5, Form.Apply, "ColumnAppend.bytes", "bytes", [4,3], [1], []),
                new(6, Form.Select, "Select", "bytes", [1,5,4], [], []),
                new(7, Form.Apply, "ByteCount", "int", [6], [], [])
            ], 7));
            CheckNumeric(extent, (0,0,48 + size), (1,size > half ? 5 : 0,size > half ? 0 : 52 + 2 * size));
        }

        // No reinterpretation of an untrusted length or unbounded code
        // expansion. Each empty child in this literal is valid.
        var header = OwnedColumn.Empty("bytes");
        var many = new byte[header.Length + 4097 * sizeof(int)];
        header.CopyTo(many, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(many.AsSpan(header.Length - 4), 4097);
        if (OwnedColumn.Count("bytes", many) != 4097) throw new Exception("Invalid column budget fixture.");
        try { Cil.EmitNumeric(Select(many)); throw new Exception("Unbounded CIL specialization."); }
        catch (InvalidDataException error) when (error.Message.StartsWith("GV3011:", StringComparison.Ordinal)) { }

        // A projected bytes cell remains a normal immutable table. Its
        // contents can be read without exposing the enclosing column.
        var packets = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"), new byte[] { 2, 99, 7 });
        packets = OwnedColumn.Append("bytes", packets, new byte[] { 8 });
        CheckNumeric(new ScalarPlan(Plan.Create([
            Argument(), Data(2, packets),
            new(3, Form.Apply, "ColumnGet.bytes", "bytes", [2,1], [], []),
            Number(4, 1), new(5, Form.Apply, "ByteAt", "int", [3,4], [], [])
        ], 5)), (0,0,99), (1,5,0), (2,3,0));

        // Unsupported raw addressing cannot interpret an edited column as
        // a byte offset, even if no result would demand that operation.
        Reject(() => Cil.EmitNumeric(new ScalarPlan(Plan.Create([
            Argument(), Data(2, OwnedColumn.Empty("int")), Data(3, OwnedColumn.Empty("bytes")),
            new(4, Form.Apply, "ColumnAppend.int", "bytes", [2,1], [], []),
            new(5, Form.Apply, "ColumnAppend.bytes", "bytes", [3,4], [], []),
            new(6, Form.Apply, "ColumnGet.bytes", "bytes", [5,1], [], []),
            new(7, Form.Apply, "ByteAt", "int", [6,1], [], [])
        ], 1))));

        static Activity Argument() => new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        static Activity Number(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
        static Activity Data(int id, byte[] bytes) =>
            new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };
    }

    private static void CheckNumeric(ScalarPlan plan, params (int Input, int Status, long Value)[] cases)
    {
        var copy = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        var image = Cil.EmitNumeric(copy);
        if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(plan))) throw new Exception("Unstable column deployment.");
        var method = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;
        var run = method.CreateDelegate<NumericRun>();
        foreach (var (input, status, value) in cases)
        {
            long reference = 0;
            int error = 0;
            try { reference = (int)ScalarRunner.RunChecked(copy, input); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { error = 1 + (int)failure; }
            if ((error, reference) != (status, value))
                throw new Exception($"Checked execution of {input} returned ({error}, {reference}), expected ({status}, {value}).");
            int code = run([input], out long result);
            if ((code, result) != (status, value))
                throw new Exception($"Nested CIL input {input} returned ({code}, {result}), expected ({status}, {value}).");
        }
    }
}
