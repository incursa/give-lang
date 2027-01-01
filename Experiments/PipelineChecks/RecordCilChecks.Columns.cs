// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;

internal static partial class RecordCilChecks
{
    private static void ColumnResults()
    {
        var edited = new Kernel(Compile("""
            private const int[] Rates = Append(Append(int[](), 2), 5);
            public record Summary { int original; int total; }
            public Summary main(int n) {
                var xs = ReplaceAt(Rates, 1, n);
                var total = 0;
                for (var i = 0; i < n; i++) { total += xs[i]; }
                return Summary(Rates[1],total);
            }
            """));
        foreach (var (n, total) in new[] { (-1, 0), (0, 0), (1, 2), (2, 4) })
            edited.Check(n, 0, Record("Summary", ("original", 5), ("total", total)));
        edited.Check(3, 3);
        edited.Check(int.MaxValue, 1);
        if (edited.Run.Module.Assembly.GetExportedTypes().Select(t => t.Name).Order().ToArray()
                is not ["Records", "Summary"] ||
            FixedEditCilChecks.Decode(edited.Run.GetMethodBody()!.GetILAsByteArray()!).Any(op =>
                op == OpCodes.Newarr || op == OpCodes.Box || op == OpCodes.Call))
            throw new Exception("Private columns must not add public types or heap copies.");

        var stock = new Kernel(Compile("""
            private record Part { int value; }
            private record Item { Part part; int count; }
            public record Amount { int price; int quantity; }
            public record Order { int length; Amount line; }
            public Order main(int n) {
                var items = Append(Append(Item[](),Item(Part(n),3)),Item(Part(25),4));
                return Order(Count(items),Amount(items[n].part.value,items[n].count));
            }
            """));
        foreach (int n in new[] { 0, 1, 2, -1, int.MinValue, int.MaxValue })
            stock.Check(n, n is 0 or 1 ? 0 : 3);

        var table = new Kernel(Compile("""
            private const bytes Samples = Unhex("ff00808103");
            public record Readings { int first; int sum; }
            public Readings main(int n) {
                var sum = 0;
                foreach (var item in Slice(Samples,n,2)) { sum += item; }
                return Readings(Samples[n],sum);
            }
            """));
        table.Check(0, 0, Record("Readings", ("first", 255), ("sum", 255)));
        table.Check(2, 0, Record("Readings", ("first", 128), ("sum", 257)));
        table.Check(4, 3);
        table.Check(-1, 3);

        // Independently authored model. A malformed literal belongs to
        // the selected observation, and must not invalidate the other arm.
        var malformed = new Kernel(new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(OwnedColumn.Empty("uint")) },
            new(3, Form.Apply, "ColumnCount.int", "int", [2], [1], []),
            new(4, Form.Constant, "Const", "int", [], [-1], [], Literal: 9),
            new(5, Form.Select, "Select", "int", [1, 3, 4], [], []),
            new(6, Form.Apply, "PublishRecord", "record.Result.value.int", [5], [], [])
        ], 6)));
        malformed.Check(0, 0, Record("Result", ("value", 9)));
        malformed.Check(1, 5);

        // An updated column is private storage. An ordinary byte consumer
        // cannot read its edit position, even on a dormant path.
        Reject(() => Cil.EmitRecord(new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(OwnedColumn.Empty("int")) },
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
            new(4, Form.Apply, "ByteCount", "int", [3], [], []),
            new(5, Form.Apply, "PublishRecord", "record.Result.value.int", [1], [], [])
        ], 5))));
    }
}
