// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class ColumnCaptureChecks
{
    private delegate int Kernel(long[] input, out long result);

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Const(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Data(int id, int first) =>
        new(id, Form.Constant, "Bytes", "bytes", [], [], [])
        {
            Bytes = new(OwnedColumn.Append("int", OwnedColumn.Append("int", OwnedColumn.Empty("int"), first), 5))
        };

    private static readonly Plan Sum = Plan.Create([
        Arg(1), Arg(2), Arg(3, "bytes"), Const(4, 0),
        new(5, Form.Apply, "Truth", "bool", [4], [], []),
        new(6, Form.Apply, "Copy", "bytes", [3], [], []),
        new(7, Form.Apply, "ColumnGet.int", "int", [6, 2], [], []),
        new(8, Form.Apply, "Add", "int", [1, 7], [], []),
        new(9, Form.Apply, "IterationResult", "iteration.int", [5, 8], [], [])
    ], 9);

    private static ScalarPlan Loop(Plan main) => new(main, [new("Sum", Sum)]);

    internal static void Run()
    {
        var source = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText("""
            namespace Demo;
            private const int[] A = Append(Append(int[](), 2), 5);
            public int main(int n) {
                var xs = A;
                var total = 0;
                for (var i = 0; i < n; i++) { total = total + xs[i]; }
                return total;
            }
            """, "Capture.gv")));
        Check(source.Scalar ?? throw new Exception(string.Join(", ", source.Diagnostics)),
            (int.MinValue, 0, 0), (0, 0, 0), (1, 0, 2), (2, 0, 7), (3, 3, 0));

        // Two callers share an origin. A serial predecessor on the second
        // caller's copy must run only if that particular capture is demanded.
        Check(Loop(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2), Const(4, 1),
            new(5, Form.Apply, "Div", "int", [4, 2], [], []),
            new(6, Form.Apply, "Copy", "bytes", [3], [], [5]),
            new(7, Form.Apply, "Less", "int", [1, 2], [], []),
            new(8, Form.Apply, "Iterate.Sum", "int", [4, 2, 3], [7], []),
            new(9, Form.Apply, "Iterate.Sum", "int", [1, 2, 6], [-7], []),
            new(10, Form.Select, "Select", "int", [7, 8, 9], [], [])
        ], 10)), (-1, 0, 2), (0, 0, 0), (1, 2, 0));

        // Even a nonempty loop can skip its capture. The second visit
        // demands Count and must preserve the outer Require before decoding.
        var count = Plan.Create([
            Arg(1), Arg(2), Arg(3, "bytes"), Const(4, 0),
            new(5, Form.Apply, "Truth", "bool", [4], [], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [3], [2], []),
            new(7, Form.Select, "Select", "int", [2, 6, 1], [], []),
            new(8, Form.Apply, "IterationResult", "iteration.int", [5, 7], [], [])
        ], 8);
        ScalarPlan Count(Activity data) => new(Plan.Create([
            Arg(1), Const(2, 0), data, Const(4, 2),
            new(5, Form.Apply, "Less", "int", [4, 1], [], []),
            new(6, Form.Apply, "Require", "bytes", [5, 3], [], []),
            new(7, Form.Apply, "Iterate.Count", "int", [1, 2, 6], [], [])
        ], 7), [new("Count", count)]);
        Check(Count(Data(3, 2)), (0, 0, 0), (1, 0, 0), (2, 4, 0), (3, 0, 2));
        Check(Count(Data(3, 2) with { Bytes = new([255]) }), (1, 0, 0), (2, 4, 0), (3, 5, 0));

        // A capture can cross a second loop boundary, still positionally.
        var outer = Plan.Create([
            Arg(1), Arg(2), Arg(3, "bytes"), Const(4, 1), Const(5, 0),
            new(6, Form.Apply, "Truth", "bool", [5], [], []),
            new(7, Form.Apply, "Iterate.Sum", "int", [4, 1, 3], [], []),
            new(8, Form.Apply, "BlockResult", "iteration.int", [6, 7], [], [])
        ], 8);
        Check(new ScalarPlan(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2),
            new(4, Form.Apply, "Iterate.Outer", "int", [1, 2, 3], [], [])
        ], 4), [new("Outer", outer), new("Sum", Sum)]), (0, 0, 0), (1, 0, 2), (3, 0, 6));

        // An edited actual crosses both steps and is shared across visits.
        Check(new ScalarPlan(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2),
            new(4, Form.Apply, "ColumnSet.int", "bytes", [3, 2, 1], [], []),
            new(5, Form.Apply, "Iterate.Outer", "int", [1, 2, 4], [], [])
        ], 5), [new("Outer", outer), new("Sum", Sum)]), (0, 0, 0), (1, 0, 1), (3, 0, 9));

        // The byte iterator supplies its octet as the index. The column
        // comes from the fourth argument, after an unrelated capture.
        var byByte = Plan.Create([
            Arg(1), Arg(2), Arg(3), Arg(4, "bytes"),
            new(5, Form.Apply, "Truth", "bool", [3], [], []),
            new(6, Form.Apply, "ColumnGet.int", "int", [4, 2], [], []),
            new(7, Form.Apply, "Add", "int", [1, 6], [], []),
            new(8, Form.Apply, "IterationResult", "iteration.int", [5, 7], [], [])
        ], 8);
        Check(new ScalarPlan(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2),
            new Activity(4, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new([1, 0]) },
            new(5, Form.Apply, "IterateBytes.ByByte", "int", [4, 2, 1, 3], [], [])
        ], 5), [new("ByByte", byByte)]), (0, 0, 7), (1, 0, 5));

        // One step can receive equal bytes through distinct literals or
        // a conditional capture. Both callers execute on a positive count.
        foreach (var other in new Activity[] {
            Data(4, 2),
            new(4, Form.Select, "Select", "bytes", [1, 3, 3], [], [])
        })
            Check(Loop(Plan.Create([
                Arg(1), Const(2, 0), Data(3, 2), other,
                new(5, Form.Apply, "Iterate.Sum", "int", [1, 2, 3], [], []),
                new(6, Form.Apply, "Iterate.Sum", "int", [1, 5, 4], [], [])
            ], 6)), (0, 0, 0), (1, 0, 4), (2, 0, 14), (3, 3, 0));

        // Even a dormant arm of an unused call must agree on the bytes.
        Reject(Loop(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2), Data(4, 9),
            new(5, Form.Select, "Select", "bytes", [2, 4, 3], [], []),
            new(6, Form.Apply, "Iterate.Sum", "int", [1, 2, 3], [], []),
            new(7, Form.Apply, "Iterate.Sum", "int", [1, 2, 5], [2], [])
        ], 6)));
        // An edit over another base still conflicts with a static
        // caller. A dormant caller cannot hide the incompatible origin.
        foreach (var other in new Activity[] {
            Data(5, 9),
            new(5, Form.Apply, "ColumnAppend.int", "bytes", [4, 1], [], []),
            new(5, Form.Apply, "ColumnSet.int", "bytes", [4, 2, 1], [], [])
        })
            Reject(Loop(Plan.Create([
                Arg(1), Const(2, 0), Data(3, 2), Data(4, 9), other,
                new(6, Form.Apply, "Iterate.Sum", "int", [1, 2, 3], [], []),
                new(7, Form.Apply, "Iterate.Sum", "int", [1, 2, 5], [2], [])
            ], 6)));

        // Check all uses of an edited capture, including an unused raw
        // byte observation or a mismatched schema behind a copy.
        foreach (var op in new[] { "ByteCount", "ColumnCount.char" })
        {
            var hidden = Plan.Create([
                Arg(1), Arg(2), Arg(3, "bytes"), Const(4, 0),
                new(5, Form.Apply, "Truth", "bool", [4], [], []),
                new(6, Form.Apply, "Copy", "bytes", [3], [], []),
                new(7, Form.Apply, op, "int", [6], [], []),
                new(8, Form.Apply, "IterationResult", "iteration.int", [5, 1], [], [])
            ], 8);
            Reject(new ScalarPlan(Plan.Create([
                Arg(1), Const(2, 0), Data(3, 2),
                new(4, Form.Apply, "ColumnAppend.int", "bytes", [3, 1], [], []),
                new(5, Form.Apply, "Iterate.Hidden", "int", [2, 1, 4], [], [])
            ], 5), [new("Hidden", hidden)]));
        }
        // Capture position is distinct from the byte iteration source.
        Reject(new ScalarPlan(Plan.Create([
            Arg(1), Const(2, 0), Data(3, 2),
            new(4, Form.Apply, "ColumnAppend.int", "bytes", [3, 1], [], []),
            new(5, Form.Apply, "IterateBytes.ByByte", "int", [4, 2, 1, 3], [], [])
        ], 5), [new("ByByte", byByte)]));
        Reject(Loop(Plan.Create([
            Arg(1, "bytes"), Const(2, 0), Const(3, 1),
            new(4, Form.Apply, "Iterate.Sum", "int", [3, 2, 1], [], [])
        ], 4)));
    }

    private static void Reject(ScalarPlan plan)
    {
        foreach (var emit in new Func<ScalarPlan, byte[]>[] { Cil.EmitNumeric, NumericWasm.Emit })
            try { emit(plan); throw new Exception("Unverified column capture accepted."); }
            catch (InvalidDataException ex) when (ex.Message.Contains("GV3010")) { }
    }

    // Emit the standard numeric.cjs vectors for direct Wasm and JS checks.
    private static void Check(ScalarPlan source, params (int Input, int Status, int Value)[] cases)
    {
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(source.Write()));
        var method = Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!
            .GetMethod("Run")!.CreateDelegate<Kernel>();
        foreach (var (input, status, value) in cases)
        {
            foreach (var proof in new[] { false, true })
            {
                int error = 0, result = 0;
                try { result = (int)(proof ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input)); }
                catch (DivideByZeroException) { error = 2; }
                catch (ArgumentOutOfRangeException) { error = 3; }
                catch (ContractException) { error = 4; }
                catch (InvalidDataException) { error = 5; }
                if ((error, result) != (status, value)) throw new Exception($"Capture reference mismatch at {input}.");
            }
            if (method([input], out long actual) != status || actual != value)
                throw new Exception($"CIL capture mismatch at {input}.");
        }
        var vectors = cases.Select(v => new { input = new[] { v.Input }, error = v.Status, value = v.Value });
        Console.WriteLine(JsonSerializer.Serialize(new { wasm = NumericWasm.Emit(plan), plan = JsonElement.Parse(plan.Write()), vectors }));
    }
}
