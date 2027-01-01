// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Monad.Computation;
using Monad.Computation.Frozen;

internal static partial class TypedChecks
{
    private static void ColumnSeriesCases(Action<string, EntryPackage, object[][], ScalarPlan?> compare)
    {
        void Check(string name, EntryPackage package, object[][] args) => compare(name, package, args, null);
        static EntryPackage Source(string source) => Package("namespace Sample; " + source, BrowserEntry);
        object[][] samples = [[-1], [0], [1], [2], [31], [32], [33], [63], [64], [65], [1023], [1024],
            [1025], [2049], [32767], [32768], [32769]];

        const string snapshot = """
            public int main(int n) {
                var entries = int[]();
                for (var i = 0; i < n; i++) { entries = Append(entries, i); }
                var a = ReplaceAt(entries, n / 2, 42);
                var b = ReplaceAt(a, 0, 3);
                return entries[n - 1] + entries[n / 2] + a[n / 2] + b[0] + a[0];
            }
            """;
        Check("column-growth", Source(snapshot), samples);
        Check("column-note", Source("""
            public bytes main(int n) {
                var items = string[]();
                for (var i = 0; i < n; i++) { items = Append(items, FormatInt(i)); }
                var original = items;
                var edited = ReplaceAt(items, n / 2, "xx");
                var longer = Append(edited, "last");
                return Utf8(Concat(Concat(original[n / 2],edited[n / 2]),Concat(longer[n-1],longer[n])));
            }
            """), samples);

        // Build the wire input once. Repeated appends through the library
        // would also repeatedly materialize the entire byte array.
        static byte[] Input(int size)
        {
            var header = OwnedColumn.Empty("bool");
            var bytes = new byte[header.Length + size];
            header.CopyTo(bytes, 0);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(header.Length - 4), size);
            for (int i = 0; i < size; i++) bytes[header.Length + i] = (byte)(i % 7 == 0 ? 1 : 0);
            return bytes;
        }
        var rows = new[] { 0, 1, 31, 32, 33, 1023, 1024, 1025, 32767, 32768, 32769 }
            .Select(size => new object[] { Input(size) }).ToList();
        var invalid = Input(32769);
        invalid[^1] = 2;
        rows.Add([invalid]);
        rows.Add([invalid[..^1]]);
        Check("column-append-page", ColumnEntry("ColumnAppend", "bool"), [.. rows]);
        Check("column-update-page", ColumnEntry("ColumnSet", "bool"), [.. rows]);

        // A scalar plan with an embedded column can run unchanged on
        // all three paths. Reading the earlier append after an edit
        // detects accidental mutation of a shared page.
        void Numeric(string name, Plan plan, object[][] args)
        {
            var package = new EntryPackage([new(BrowserEntry, plan)], [BrowserEntry]);
            compare(name, package, args, Reopen(new ScalarPlan(plan)));
        }
        foreach (int size in new[] { 32, 1024, 32768 })
        {
            var plan = Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(Input(size)) },
                new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
                new(4, Form.Apply, "Truth", "bool", [3], [], []),
                new(5, Form.Apply, "ColumnAppend.bool", "bytes", [2, 4], [], []),
                new(6, Form.Apply, "ColumnSet.bool", "bytes", [5, 1, 4], [], []),
                new(7, Form.Apply, "ColumnGet.bool", "bool", [6, 1], [], []),
                new(8, Form.Apply, "Flag", "int", [7], [], []),
                new(9, Form.Apply, "ColumnGet.bool", "bool", [5, 1], [], []),
                new(10, Form.Apply, "Flag", "int", [9], [], []),
                new(11, Form.Apply, "Add", "int", [8, 10], [], [])
            ], 11);
            Numeric("column-branch-" + size, plan, [[int.MinValue], [-1], [0], [1], [size / 2],
                [size - 1], [size], [size + 1], [int.MaxValue]]);
        }
        // The replacement operand is evaluated before decoding the
        // malformed column, which in turn precedes the index check.
        Numeric("column-operand-order", Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(OwnedColumn.Empty("int")[..^1]) },
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 10),
            new(4, Form.Apply, "Div", "int", [3, 1], [], []),
            new(5, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 4], [], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [5], [], [])
        ], 6), [[int.MinValue], [-1], [0], [1], [int.MaxValue]]);
    }
}
