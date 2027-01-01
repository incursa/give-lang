// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private static readonly Activity Parameter = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);

    private static MapPlan Binary(string op, int constant, bool reverse = false) => MapPlan.Create(Plan.Create([
        Parameter, new(2, Form.Constant, "Const", "int", [], [], [], Literal: constant),
        new(3, Form.Apply, op, "int", reverse ? [2, 1] : [1, 2], [], [])
    ], 3));

    private static (int Status, byte[]? Output) CollectionResult(Func<byte[]> run)
    {
        try { return (0, run()); }
        // The wrapping integer runtime signals a zero divisor as invalid data.
        catch (InvalidDataException e) when (e.Message == "division by zero") { return (2, null); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { return ((int)failure + 1, null); }
    }

    private static object CollectionVector(string name, byte[] input, Func<byte[]> reference, Func<byte[]>? cil)
    {
        var (status, expected) = CollectionResult(reference);
        if (cil != null)
        {
            var (actual, output) = CollectionResult(cil);
            if (actual != status || (expected == null ? output != null : output == null || !expected.SequenceEqual(output)))
                throw new Exception($"{name} CIL differs from the reference for {input.Length} input bytes.");
        }
        return new { input, status, expected };
    }

    private static byte[] Ints(int[] values)
    {
        byte[] bytes = new byte[sizeof(int) * values.Length];
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(sizeof(int) * i), values[i]);
        return bytes;
    }

    internal static void Maps()
    {
        int[][] samples = [[], [0], [1], [-1], [int.MinValue], [int.MaxValue], [1, 2, -1, 0], [31, 32],
            [0, 31, 1, 63], [int.MinValue, -7, 0, 2, int.MaxValue], [.. Enumerable.Range(0, 32)], [2]];
        void Check(string name, MapPlan original, bool supportsCil = true)
        {
            var plan = MapPlan.Read(Encoding.UTF8.GetBytes(original.Write()));
            byte[] wasm = NumericWasm.EmitMap(plan);
            if (!wasm.SequenceEqual(NumericWasm.EmitMap(original))) throw new Exception($"Unstable {name} image.");
            Func<int[], CancellationToken, int[]>? invoke = null;
            if (supportsCil)
                invoke = Assembly.Load(Cil.EmitMap(plan)).GetType("Monad.Generated.IntegerMap")!
                    .GetMethod("Run")!.CreateDelegate<Func<int[], CancellationToken, int[]>>();
            else
            {
                try { Cil.EmitMap(plan); throw new Exception($"Expected a CIL refusal for {name}."); }
                catch (InvalidDataException) { }
            }
            var vectors = samples.Select(items => CollectionVector(name, Ints(items),
                () => Ints(MapRunner.Run(plan, items, 1)), invoke == null ? null : () => Ints(invoke(items, default))));
            Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, supportsCil, vectors }));
        }

        foreach (string op in new[] { "Add", "Sub", "Mul", "Less", "BitAnd", "BitOr", "BitXor" })
            Check(op, Binary(op, 0x51234abc));
        foreach (string op in new[] { "Shl", "Shr", "Ushr", "RotateLeft", "RotateRight" })
            Check(op, Binary(op, int.MinValue + 3, true));

        var shift = new Activity(3, Form.Apply, "Shl", "int", [2, 1], [1], []);
        var constant = new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: 17);
        var select = new Activity(5, Form.Select, "Select", "int", [1, 3, 4], [], []);
        var otherwise = new Activity(4, Form.Apply, "Mul", "int", [2, 2], [-1], []);
        Check("choose", MapPlan.Create(Plan.Create([Parameter, constant, shift, otherwise, select,
            new(6, Form.Apply, "Add", "int", [5, 5], [], [])], 6)));
        Check("guarded", MapPlan.Create(Plan.Create([Parameter, constant, shift with { Name = "Div" },
            otherwise, select, new(6, Form.Apply, "Add", "int", [5, 5], [], [3, 4])], 6)), false);
        var divide = new Activity(2, Form.Apply, "Mod", "int", [1, 1], [], []);
        var copy = new Activity(3, Form.Apply, "Copy", "int", [1], [], []);
        Check("unused", MapPlan.Create(Plan.Create([Parameter, divide, copy], 3)), false);
        Check("required", MapPlan.Create(Plan.Create([Parameter, divide, copy with { After = [2] }], 3)), false);
        Check("divide", Binary("Div", -1), false);
        Check("remainder", Binary("Mod", -1), false);
        var deep = Enumerable.Range(2, Plan.MaxActivities - 1)
            .Select(id => copy with { Id = id, Inputs = [id - 1] });
        Check("deep", MapPlan.Create(Plan.Create([Parameter, .. deep], Plan.MaxActivities)));
        Refuse(() => NumericWasm.EmitMap(MapPlan.Unary("Host.Value", "int", "int", Effect.Read)));
        Refuse(() => NumericWasm.EmitMap(MapPlan.Unary("Host.Encode", "text", "bytes")));
    }
}
