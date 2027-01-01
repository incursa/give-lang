// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

internal static partial class TypedChecks
{
    // Keep opaque bytes at the public boundary. The same private column
    // can be consumed by an unrelated reader or decoded by the reference.
    private static EntryPackage WordColumn(string port, string op)
    {
        List<Activity> steps = [new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0)];
        int Apply(string name, string type, params int[] inputs)
        {
            steps.Add(new(steps.Count + 1, Form.Apply, name, type, [.. inputs], [], []));
            return steps.Count;
        }
        int Constant(int value)
        {
            steps.Add(new(steps.Count + 1, Form.Constant, "Const", "int", [], [], [], Literal: value));
            return steps.Count;
        }

        if (op == "ColumnCount") Apply(op + "." + port, "int", 1);
        else if (op == "ColumnGet")
        {
            int field = Apply(op + "." + port, port, 1, Constant(0));
            int text = Apply(port == "long" ? "FormatLong" : "FormatPrimitive", "text", field);
            Apply("Utf8", "bytes", text);
        }
        else
        {
            // Republish the first cell at a page boundary. The original
            // first row must round-trip even if the edited row is elsewhere.
            int value = Apply("ColumnGet." + port, port, 1, Constant(0));
            if (op == "ColumnAppend") Apply(op + "." + port, "bytes", 1, value);
            else Apply(op + "." + port, "bytes", 1, Constant(32), value);
        }
        return new([new(BrowserEntry, Plan.Create([.. steps], steps.Count))], [BrowserEntry]);
    }

    private static void WordColumnCases(Action<string, EntryPackage, object[][], ScalarPlan?> check)
    {
        foreach (string port in new[] { "bit", "sbyte", "byte", "short", "ushort", "uint", "long", "ulong" })
        {
            int width = port == "bit" ? 1 : Integral.Width(port);
            bool signed = Integral.Signed(port);
            Int128 high = (Int128)1 << (signed ? width - 1 : width);
            object first = Integral.FromNumber(port, signed ? -high : high - 1);
            object last = Integral.FromNumber(port, signed ? high - 1 : 0);
            byte[] empty = OwnedColumn.Empty(port), one = OwnedColumn.Append(port, empty, first);
            var many = one;
            for (int i = 1; i < 65; i++) many = OwnedColumn.Append(port, many, last);
            byte[] malformed = [.. many];
            if (port == "bit") malformed[^1] = 2;
            else malformed[40] ^= 1;
            object[][] inputs = [[one], [many], [empty], [malformed], [many[..^1]], [OwnedColumn.Empty("int")],
                [OwnedColumn.Append(port, empty, last)], [new byte[1]]];
            foreach (string op in new[] { "ColumnCount", "ColumnGet", "ColumnAppend", "ColumnSet" })
                check(op + "-" + port, WordColumn(port, op), inputs, null);

            string source = $$"""
                public int main(int n) {
                    var original=Append({{port}}[](),({{port}})n);
                    var edited=ReplaceAt(original,0,({{port}})1);
                    return (int)original[0] - (int)edited[0];
                }
                """;
            // The retained array is a product of count and typed columns.
            // The numeric CIL profile uses the flattened scalar plan for
            // the same source, including the original and edited aliases.
            check("array-" + port, Package("namespace Sample; " + source, BrowserEntry),
                [[int.MinValue], [-1], [0], [1], [2], [128], [256], [65535], [int.MaxValue]], Reopen(Compile(source)));
        }
    }
}
