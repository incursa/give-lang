// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Library;

internal static partial class NumericChecks
{
    private static void LoweringChecks(long[] edges)
    {
        static MethodBody Body(ScalarPlan plan) => Assembly.Load(Cil.EmitNumeric(plan))
            .GetType("Give.Generated.Numeric")!.GetMethod("Run")!.GetMethodBody()!;

        // The ABI still validates every input cell before any contract or
        // selected computation, even when only the first field is returned.
        const string prefix = "record P{long x; int count; bool active;} long main(P p){";
        var identity = Compile(prefix + "return p.x;}");
        if (Body(identity).LocalVariables.Count != 3) throw new Exception("Input recopied or flagged.");
        var combinations = from x in edges from count in new long[] { int.MinValue, -1, 0, 31, 32, 63, 64, int.MaxValue }
                           from active in new long[] { 0, 1 } select new[] { x, count, active };
        Verify(identity, combinations);
        Verify(Compile(prefix + "return Require(p.active, (p.x / p.count) << p.count);}"), combinations);

        // A successful closed bound and a literal must give exactly the same
        // code. Inspect the unsigned branch in each image independently.
        var interval = Compile("long main(long n){return Require(n>=0 && n<=(Widen(1)<<32)-1,n);}");
        var literal = Compile("long main(long n){return Require(n>=0 && n<=4294967295,n);}");
        var wasm = NumericWasm.Emit(interval);
        var body = Body(interval);
        byte[] cilComparison = [(byte)OpCodes.Ldc_I8.Value, .. BitConverter.GetBytes((long)uint.MaxValue),
            (byte)OpCodes.Ble_Un.Value];
        byte[] wasmComparison = [0x20, 0, 0x42, 0xff, 0xff, 0xff, 0xff, 0x0f, 0x56, 4, 0x40];
        if (!Cil.EmitNumeric(interval).SequenceEqual(Cil.EmitNumeric(literal)) ||
            !wasm.SequenceEqual(NumericWasm.Emit(literal)) || body.LocalVariables.Count != 2 ||
            body.GetILAsByteArray()!.AsSpan().IndexOf(cilComparison) < 0 ||
            wasm.AsSpan().IndexOf(wasmComparison) < 0)
            throw new Exception("Expected a single unsigned test of the closed interval.");
        Verify(interval, edges.Concat([4294967294L, 4294967295L, 4294967296L]).Select(n => new[] { n }));

        // Same subject, different guard and serial obligations. A constant
        // bound is not interchangeable with an ordered literal.
        var ordered = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Apply, "AtLeast", "bool", [1, 2], [], []),
            new(4, Form.Apply, "Flag", "int", [3], [], []),
            new(5, Form.Apply, "Div", "int", [1, 2], [4], []),
            new(6, Form.Constant, "Const", "int", [], [4], [5], Literal: 10),
            new(7, Form.Apply, "AtMost", "bool", [1, 6], [4], []),
            new(8, Form.Select, "Select", "bool", [4, 7, 3], [], []),
            new(9, Form.Apply, "Flag", "int", [8], [], []),
            new(10, Form.Apply, "Require", "int", [9, 1], [], [])
        ], 10));
        Verify(ordered, [[-1], [0], [1], [11], [int.MaxValue]]);

        var tooLarge = new List<Activity>
        {
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Add", "int", [1, 1], [], [])
        };
        while (tooLarge.Count < 24)
        {
            int previous = tooLarge.Count;
            tooLarge.Add(new(previous + 1, Form.Select, "Select", "int", [1, previous, previous], [], []));
        }
        var dag = new ScalarPlan(Plan.Create([.. tooLarge], tooLarge.Count));
        foreach (var emit in new Func<ScalarPlan, byte[]>[] { Cil.EmitNumeric, NumericWasm.Emit })
            try { emit(dag); throw new Exception("Exceeded structured expansion limit."); }
            catch (InvalidDataException e) when (e.Message.Contains("GV3011")) { }
    }

    // Directly authored checked DAGs vary sharing, signed arm guards, skipped
    // completion edges, partial arithmetic and the path of first demand.
    private static void GeneratedGraphs(long[] edges)
    {
        var random = new Random(329083);
        string[] ops = ["Add", "Sub", "Mul", "Div", "Mod", "BitXor", "BitAnd", "BitOr"];
        for (int sample = 0; sample < 32; sample++)
        {
            List<Activity> nodes = [new(1, Form.Argument, "Parameter", "long", [], [], [], Literal: 0)];
            int Apply(string op, string type, int[] args, int guard = 0, int after = 0)
            {
                nodes.Add(new(nodes.Count + 1, op == "Select" ? Form.Select : Form.Apply, op, type,
                    [.. args], guard == 0 ? [] : [guard], after == 0 ? [] : [after]));
                return nodes.Count;
            }
            var values = new List<int> { 1 };
            foreach (int n in new[] { -1, 0, 1, 2, 31, 64, int.MinValue, int.MaxValue })
            {
                nodes.Add(new(nodes.Count + 1, Form.Constant, "Const", "int", [], [], [], Literal: n));
                values.Add(Apply("Widen", "long", [nodes.Count]));
            }
            int Pick() => values[random.Next(values.Count)];
            int last = 1;
            for (int j = 0; j < 8; j++)
            {
                int x = Pick(), y = Pick();
                int flag = Apply("Less", "int", [j % 2 == 0 ? 1 : x, y]);
                int Branch(int sign) => Apply(ops[random.Next(ops.Length)], "long",
                    random.Next(2) == 0 ? [x, last] : [last, y], sign * flag);
                int yes = Branch(1), no = Branch(-1);
                int choice = Apply("Select", "long", [flag, yes, no]);
                last = random.Next(4) switch
                {
                    0 => Apply("Require", "long", [flag, choice]),
                    1 => Apply("Copy", "long", [choice], after: random.Next(2) == 0 ? yes : no),
                    2 => Apply("Add", "long", [choice, last]),
                    _ => choice
                };
                values.Add(last);
            }
            var plan = new ScalarPlan(Plan.Create([.. nodes], last));
            Verify(plan, edges.Concat(Enumerable.Range(0, 64)
                .Select(_ => random.NextInt64(long.MinValue, long.MaxValue))).Select(n => new[] { n }));
        }
    }
}
