// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Verify;

internal static class Differential
{
    public static void Arithmetic(NativeHost? native)
    {
        Example[] invalid = [
            new([7, (long)int.MaxValue + 1, 0, 0], Outcome.Invalid),
            new([0, 1, 2, (long)int.MinValue - 1], Outcome.Invalid)
        ];
        Calculate(Fixture("Arithmetic.gv"), [.. Oracle.ArithmeticCases(), .. invalid], native);
    }

    public static void Loops(NativeHost? native) =>
        Calculate(Fixture("Balances.gv"), Oracle.LoopCases().ToArray(), native);

    public static void Wide(NativeHost? native)
    {
        const string function = """
            long Calculate(int kind, long x, long y) {
                if (kind == 0) { return x + y; }
                if (kind == 1) { return x - y; }
                if (kind == 2) { return x * y; }
                if (kind == 3) { return x / y; }
                return x % y;
            }
            """;
        var scalar = Scalar(function + """
            record Input { int kind; long x; long y; }
            long main(Input row) { return Calculate(row.kind, row.x, row.y); }
            """);
        var entry = Entry(function + "public long main(int kind, long x, long y) { return Calculate(kind, x, y); }");
        Compare(scalar, entry, [.. Oracle.WideCases()], native, [("kind", "int"), ("x", "long"), ("y", "long")], true);
    }

    public static void Bytes(NativeHost? native)
    {
        // Fill the last byte of the first Wasm page, the first of the next,
        // and the last byte of the 1 MiB body. The input buffer stays mutable.
        const int size = 1 << 20;
        var bytes = new byte[size];
        bytes[0] = 177;
        bytes[65535] = 254;
        bytes[65536] = 19;
        bytes[^1] = 211;
        var body = Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) },
            new(3, Form.Apply, "ByteAt", "int", [2, 1], [], [])
        ], 3);
        Array.Clear(bytes);
        Throws<InvalidDataException>(() => new ByteConstant(new byte[size + 1]), "oversized byte literal");
        var scalar = Reopen(new ScalarPlan(body));
        var entry = Entry(new EntryPackage([new("Trial.main", body)], ["Trial.main"]));
        Example[] cases = [
            new([-1], Outcome.Invalid), new([0], Outcome.Int(177)), new([65534], Outcome.Int(0)),
            new([65535], Outcome.Int(254)), new([65536], Outcome.Int(19)), new([65537], Outcome.Int(0)),
            new([size - 1], Outcome.Int(211)), new([size], Outcome.Invalid), new([int.MaxValue], Outcome.Invalid),
            new([0], Outcome.Int(177))
        ];
        Compare(scalar, entry, cases, native, []);
    }

    public static void Mutations(NativeHost? native)
    {
        // One fault per selected arm. Compile real changed programs. A
        // rejection, a trap or the wrong counterexample fails the test.
        string source = Fixture("Arithmetic.gv");
        var cases = new List<Example>();
        void Change(string before, string after, int kind, int x, int y, int z, Outcome witness)
        {
            That(source.Split(before).Length == 2, $"Expected exactly one mutation site for {before}");
            source = source.Replace(before, after);
            cases.Add(new([kind, x, y, z], Oracle.Arithmetic(kind, x, y, z), witness));
        }
        Change("return x + y;", "return x - y;", 0, 7, 2, 19, Outcome.Int(5));
        Change("x >>> y", "x >> y", 5, -2, 1, 19, Outcome.Int(-1));
        Change("Require(x >= 0, x / y)", "x / y", 6, -1, 0, 19, Outcome.DivisionByZero);
        Change("y != 0 &&", "y == 0 &&", 7, 1, 0, 19, Outcome.DivisionByZero);
        Change("(x + y) + z", "x + (y + z)", 8, int.MaxValue, 1, -1, Outcome.Int(int.MaxValue));
        Change("(x + 1) + (18 / y)", "(18 / y) + (x + 1)", 10, int.MaxValue, 0, 19, Outcome.DivisionByZero);
        Change("Widen(x) * Widen(y)", "Widen(x * y)", 11, 46341, 46341, int.MinValue, Outcome.Overflow);
        Calculate(source, [.. cases], native);
    }

    private static void Calculate(string function, Example[] cases, NativeHost? native)
    {
        var scalar = Scalar(function + """
            record Input { int kind; int x; int y; int z; }
            int main(Input row) { return Calculate(row.kind, row.x, row.y, row.z); }
            """);
        var entry = Entry(function + """
            public int main(int kind, int x, int y, int z) { return Calculate(kind, x, y, z); }
            """);
        Compare(scalar, entry, cases, native, [("kind", "int"), ("x", "int"), ("y", "int"), ("z", "int")]);
    }

    // X02. Author the price graph once without source and let both readers
    // verify it. Slot 8 is the remainder, so only a partial sheet rounds up.
    public static Plan PriceGraph() => Plan.Create([
        new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
        new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
        new(3, Form.Apply, "AtLeast", "bool", [1, 2], [], []),
        new(4, Form.Apply, "Flag", "int", [3], [], []),
        new(5, Form.Constant, "Const", "int", [], [], [], Literal: 12),
        new(6, Form.Constant, "Const", "int", [], [], [], Literal: 1),
        new(7, Form.Apply, "Div", "int", [1, 5], [], []),
        new(8, Form.Apply, "Mod", "int", [1, 5], [], []),
        new(9, Form.Apply, "Add", "int", [7, 6], [8], []),
        new(10, Form.Select, "Select", "int", [8, 9, 7], [], []),
        new(11, Form.Constant, "Const", "int", [], [], [], Literal: 80),
        new(12, Form.Apply, "Mul", "int", [10, 11], [], []),
        new(13, Form.Apply, "Require", "int", [4, 12], [], [])
    ], 13);

    public static void Model(NativeHost? native)
    {
        var body = PriceGraph();
        var plan = Reopen(new ScalarPlan(body));
        var entry = Entry(new EntryPackage([new("Trial.main", body)], ["Trial.main"]));
        int[] counts = [int.MinValue, -1, 0, 1, 11, 12, 13, 24, 25, 322122539, 322122540,
            322122541, int.MaxValue, 13];
        var cases = counts.Select(n => new Example([n], Oracle.Price(n))).ToArray();
        Compare(plan, entry, cases, native, []);

        var rates = new SourceText(Fixture("Rates.gv"), "Rates.gv");
        var caller = new SourceText("""
            namespace Trial;
            import Rates;
            public int main(int labels) { return Price(labels); }
            """, "Ticket.gv");
        var bytes = GiveModule.Create("Rates", [rates]).Write();
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var pin = GiveModule.Read(bytes, digest);
        var source = new GivePackage([caller, rates], entries: ["Trial.main"]).Model;
        var pinned = new GivePackage([caller], modules: [pin], entries: ["Trial.main"]).Model;
        That(source.Write().SequenceEqual(pinned.Write()), "Rates source and pin produced different packages");
        foreach (var model in new[] { source, pinned })
        {
            var shop = Entry(model);
            foreach (var row in cases)
            {
                int n = (int)row.Cells[0];
                row.Check("Rates checked", Outcome.Observe(() => shop.RunChecked([n])));
                row.Check("Rates prepared", Outcome.Observe(() => shop.Run([n])));
            }
        }

        var edit = new SourceText(rates.Text.Replace("CentsPerSheet = 80;", "CentsPerSheet = 81;"), "Rates.gv");
        var next = GiveModule.Create("Rates", [edit]).Write();
        var stale = Throws<InvalidDataException>(() => GiveModule.Read(next, digest), "stale price pin");
        That(stale.Message.Contains("pin"), "Wrong reason for stale price refusal");
        var newPin = GiveModule.Read(next, Convert.ToHexStringLower(SHA256.HashData(next)));
        var changed = Entry(new GivePackage([caller], modules: [newPin], entries: ["Trial.main"]).Model);
        That(changed.Run([13]) is 162 && changed.RunChecked([13]) is 162 && Entry(pinned).Run([13]) is 160,
            "Changing the private price did not preserve the old pinned result");

        string unknown = plan.Write().Replace(plan.Version, "give.scalar.v999");
        Throws<InvalidDataException>(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(unknown)), "unknown scalar version");
        string wrong = plan.Write().Replace("\"Mod\"", "\"Truth\"");
        Throws<InvalidDataException>(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(wrong)), "wrong operation type");
    }

    private static void Compare(ScalarPlan plan, EntryRunner entry, Example[] cases, NativeHost? native,
        (string Name, string Type)[] fields, bool wide = false)
    {
        That(plan.Output == (wide ? "long" : "int"), "Output type changed");
        That(fields.Length == 0 ? plan.Input == "int" :
            plan.InputLayout?.Fields.Select(f => (f.Name, f.Type)).SequenceEqual(fields) == true,
            "Input layout changed");
        foreach (var row in cases)
        {
            var args = row.Cells.Select((n, i) => (fields.Length == 0 || fields[i].Type == "int") &&
                n is >= int.MinValue and <= int.MaxValue ? (object)(int)n : n).ToArray();
            object input = fields.Length == 0 ? args[0] :
                new PublishedRecord("Input", fields.Select(f => f.Name).Zip(args).ToDictionary());
            row.Check("scalar checked", Outcome.Observe(() => ScalarRunner.RunChecked(plan, input), wide));
            row.Check("scalar guided", Outcome.Observe(() => ScalarRunner.Run(plan, input), wide));
            row.Check("entry checked", Outcome.Observe(() => entry.RunChecked(args), wide));
            row.Check("entry prepared", Outcome.Observe(() => entry.Run(args), wide));
        }
        Targets.Compare(plan, cases, native);
        Console.WriteLine($"{cases.Length} oracle rows each on scalar checked/guided, entry checked/prepared, " +
            (native != null ? "CIL, Wasm and Native AOT" : "CIL and Wasm (Native AOT not requested)"));
    }
}
