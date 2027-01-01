// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;

internal static partial class TypedChecks
{
    internal static void Records()
    {
        WordReaders();
        var nested = Compile("""
            public record Reading { short low; uint high; ulong raw; }
            public record Request { bool divide; Reading sensor; ulong divisor; long tick; }
            public record Reply { Reading original; ulong result; ulong again; long next; bool negative; }
            public Reply main(Request r) {
                var x = if (r.divide) { r.sensor.raw / r.divisor } else { r.sensor.raw };
                return Reply(r.sensor, x, x, r.tick + 1, r.sensor.low < 0);
            }
            """);
        var sensor = Record("Reading", ("low", short.MinValue), ("high", uint.MaxValue), ("raw", ulong.MaxValue));
        VerifyRecord("nested", nested,
            (from divide in new[] { false, true }
             from divisor in new[] { 0UL, 1UL, 3UL, 1UL << 63 }
             from tick in new[] { long.MinValue, 4, long.MaxValue }
             select Record("Request", ("divide", divide), ("sensor", sensor), ("divisor", divisor), ("tick", tick)))
            .Cast<object>().ToArray());
        Refuse(() => NumericWasm.Emit(nested));

        VerifyRecord("guard", Compile("""
            public record Pair { int first; int second; }
            public Pair main(int n) requires(n >= 0) { return Pair(n + 1, 42 / n); }
            """), 7, 0, -1, int.MaxValue, 1);
        VerifyRecord("constant", Compile("""
            public record Pair { int first; int second; }
            public Pair main() { return Pair(7, -9); }
            """), [null]);

        // Authored directly against the model. The final leaf must stay
        // live even when the first and last are the same argument.
        var wide = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "long", [], [], [], Literal: 0),
            new(2, Form.Apply, "PublishRecord", "record.Many" +
                string.Concat(Enumerable.Range(0, 64).Select(n => $".x{n}.long")),
                [.. Enumerable.Repeat(1, 64)], [], [])
        ], 2));
        VerifyRecord("wide", wide, long.MinValue, long.MaxValue);

        static ScalarPlan Window(string expression) => Compile("""
            public record Frame { int length; int octet; }
            public Frame main(bytes b) { return Frame(ByteCount(b),
            """ + expression + "); }");
        byte[][] buffers = [[], [0], [0, 255], [1, 17], [0, 1, 2], [1, 2, 255, 128], [2, 4, 8, 16, 32]];
        VerifyRecord("direct", Window("ByteAt(b, ByteCount(b)-1)"), buffers);
        VerifyRecord("bracket", Window("b[1]"), buffers);
        VerifyRecord("selected", Window("ByteAt(if (b[0] == 0) { Slice(b, 1, 1) } else { Slice(b, 1, 2) }, 1)"), buffers);
        VerifyRecord("slice", Window("ByteAt(Slice(Slice(b, 1, 3), 1, 2), 1)"), buffers);
        VerifyRecord("skipped", Window("if (ByteCount(b) == 0) { 9 } else { b[0] }"), buffers);
        VerifyRecord("large", Window("ByteAt(b, ByteCount(b)-1)"),
            new byte[Monad.Runtime.Library.MaxUnits + 1], new byte[Monad.Runtime.Library.MaxUnits], new byte[] { 255 });

        // One load needs a nonzero offset in private memory. Index 2
        // succeeds for Marks but must fail for Codes and clear all fields.
        VerifyRecord("lookup", Compile("""
            private const bytes Marks = Utf8("xyz");
            private const bytes Codes = Utf8("AZ");
            public record Code { int length; int mark; int value; }
            public Code main(bytes b) {
                var index = b[0];
                return Code(ByteCount(b), ByteAt(Marks, index), ByteAt(Codes, index));
            }
            """), buffers);

        // Select a private row or the caller's window by input length.
        // The last byte of the private row lies on its second page.
        byte[] row = new byte[65537];
        row[^1] = 211;
        var rows = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"), row);
        var mixed = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(rows) },
            new(3, Form.Apply, "ColumnAppend.bytes", "bytes", [2,1], [], []),
            new(4, Form.Apply, "ByteCount", "int", [1], [], []),
            new(5, Form.Apply, "ColumnGet.bytes", "bytes", [3,4], [], []),
            new(6, Form.Apply, "ByteCount", "int", [5], [], []),
            new(7, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(8, Form.Apply, "Sub", "int", [6,7], [], []),
            new(9, Form.Apply, "ByteAt", "int", [5,8], [], []),
            new(10, Form.Apply, "PublishRecord", "record.Packet.size.int.last.int", [6,9], [], [])
        ], 10));
        VerifyRecord("mixed", mixed, Array.Empty<byte>(), new byte[] { 234 }, new byte[] { 17, 18 });

        Refuse(() => NumericWasm.EmitRecord(Compile("public int main(int n) { return n; }")));
        Refuse(() => NumericWasm.EmitRecord(Window("ByteCount(Retain(Slice(b, 0, 1)))")));
        Refuse(() => NumericWasm.EmitRecord(Compile("""
            public record Blob { bytes data; }
            public Blob main(bytes b) { return Blob(b); }
            """)));
        Refuse(() => NumericWasm.EmitRecord(Compile("""
            public record Label { text value; }
            public Label main(text value) { return Label(value); }
            """)));
        var conflict = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "record.Item.value.int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Field.0", "int", [1], [], []),
            new(3, Form.Apply, "PublishRecord", "record.Item.other.int", [2], [], [])
        ], 3));
        Refuse(() => NumericWasm.EmitRecord(conflict));
    }
}
