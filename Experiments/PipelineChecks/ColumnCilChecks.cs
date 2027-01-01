// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class ColumnCilChecks
{
    private delegate int Kernel(long[] input, out long output);

    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Data(int id, byte[] bytes) =>
        new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };
    private static ScalarPlan Read(string port, byte[] bytes, bool count = false) =>
        new(Plan.Create([Input, Data(2, bytes), count
            ? new(3, Form.Apply, "ColumnCount." + port, "int", [2], [], [])
            : new(3, Form.Apply, "ColumnGet." + port, port, [2, 1], [], [])], 3));

    // Independent little-endian cells, including deliberately malformed values.
    private static byte[] ArrayBytes(string port, int width, params long[] cells)
    {
        byte[] header = OwnedColumn.Empty(port);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), cells.Length);
        var data = new List<byte>(header);
        foreach (long cell in cells)
            for (int i = 0; i < width; i++) data.Add(unchecked((byte)(cell >> (8 * i))));
        return [.. data];
    }

    internal static IEnumerable<(ScalarPlan Plan, (int Input, int Status, long Value)[] Cases)> Vectors()
    {
        foreach (var (port, width, low, high) in new (string, int, long, long)[]
        {
            ("sbyte", 1, -128, 127), ("byte", 1, 0, 255), ("short", 2, -32768, 32767),
            ("ushort", 2, 0, 65535), ("int", 4, int.MinValue, int.MaxValue),
            ("uint", 4, 0, uint.MaxValue), ("long", 8, long.MinValue, 0x7f01020304050607L),
            ("ulong", 8, long.MinValue, -1), ("bool", 1, 0, 1), ("bit", 1, 0, 1), ("char", 4, 0xe000, 0x10ffff)
        })
        {
            byte[] data = ArrayBytes(port, width, low, high);
            yield return (Read(port, data, true), [(0, 0, 2)]);
            yield return (Read(port, data), [(int.MinValue, 3, 0), (-1, 3, 0), (0, 0, low), (1, 0, high),
                (2, 3, 0), (int.MaxValue, 3, 0)]);
        }

        byte[] empty = OwnedColumn.Empty("int");
        yield return (Read("int", empty, true), [(0, 0, 0)]);
        yield return (Read("int", empty), [(0, 3, 0)]);
        foreach (var (port, corrupt) in new (string, byte[])[]
        {
            ("int", []), ("int", OwnedColumn.Empty("uint")), ("int", [.. empty, 0]),
            ("int", ArrayBytes("int", 3, 1)), ("bool", ArrayBytes("bool", 1, 0, 2)),
            ("char", ArrayBytes("char", 4, 65, 0xd800)), ("bit", ArrayBytes("bit", 1, 1, 255))
        })
        {
            yield return (Read(port, corrupt, true), [(0, 5, 0)]);
            yield return (Read(port, corrupt), [(0, 5, 0), (-1, 5, 0)]);
        }

        byte[] full = new byte[TextConstants.MaxBodyBytes];
        empty.CopyTo(full, 0);
        int size = (full.Length - empty.Length) / 4;
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(40), size);
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(65536), -100);
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(full.Length - 4), 123456);
        yield return (Read("int", full), [((65536 - empty.Length) / 4, 0, -100), (size - 1, 0, 123456), (size, 3, 0)]);

        // The same immutable payload has different outcomes under two schemas.
        // Only the chosen count is demanded. No data needs to be deployed.
        yield return (new(Plan.Create([
            Input, Data(2, ArrayBytes("int", 4, 31)),
            new(3, Form.Apply, "ColumnCount.int", "int", [2], [1], []),
            new(4, Form.Apply, "ColumnCount.uint", "int", [2], [-1], []),
            new(5, Form.Select, "Select", "int", [1, 3, 4], [], [])
        ], 5)), [(0, 5, 0), (1, 0, 1)]);

        // The bytes contract must succeed before the index is demanded.
        // A failed index precedes validation even for an invalid column.
        yield return (new(Plan.Create([
            Input, Data(2, []),
            new(3, Form.Apply, "Require", "bytes", [1, 2], [], []),
            new(4, Form.Apply, "Copy", "bytes", [3], [], []),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(6, Form.Apply, "Sub", "int", [1, 5], [], []),
            new(7, Form.Apply, "Div", "int", [5, 6], [], []),
            new(8, Form.Apply, "ColumnGet.int", "int", [4, 7], [], [])
        ], 8)), [(0, 4, 0), (1, 2, 0), (2, 5, 0), (int.MinValue, 1, 0)]);

        yield return (new(Plan.Create([
            Input, Data(2, []),
            new(3, Form.Apply, "Div", "int", [1, 1], [], []),
            new(4, Form.Apply, "ColumnCount.int", "int", [2], [1], [3]),
            new(5, Form.Select, "Select", "int", [1, 4, 1], [], [])
        ], 5)), [(0, 0, 0), (1, 5, 0)]);

        yield return (new(Plan.Create([
            Input, Data(2, empty),
            new(3, Form.Apply, "Div", "int", [1, 1], [], []),
            new(4, Form.Apply, "ColumnGet.int", "int", [2, 1], [], [3])
        ], 4)), [(0, 2, 0), (1, 3, 0)]);

        // The valid sibling shares the bytes with a dormant malformed get.
        yield return (new(Plan.Create([
            Input, Data(2, ArrayBytes("int", 4, -16)),
            new(3, Form.Apply, "ColumnGet.int", "int", [2, 1], [-1], []),
            new(4, Form.Apply, "ColumnGet.long", "long", [2, 1], [1], []),
            new(5, Form.Apply, "Narrow", "int", [4], [1], []),
            new(6, Form.Select, "Select", "int", [1, 5, 3], [], [])
        ], 6)), [(0, 0, -16), (1, 5, 0)]);

        var step = Plan.Create([
            Input, Input with { Id = 2, Literal = 1 }, Data(3, ArrayBytes("int", 4, 3, -5)),
            new(4, Form.Apply, "ColumnGet.int", "int", [3, 2], [], []),
            new(5, Form.Apply, "Add", "int", [1, 4], [], []),
            new(6, Form.Apply, "Truth", "bool", [1], [], []),
            new(7, Form.Apply, "IterationResult", "iteration.int", [6, 5], [], [])
        ], 7);
        yield return (new(Plan.Create([
            Input, new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Apply, "Iterate.Accumulate", "int", [1, 2], [], [])
        ], 3), [new("Accumulate", step)]), [(0, 0, 0), (1, 0, 3), (2, 0, -2)]);
    }

    private static (int Status, long Value) Reference(ScalarPlan plan, int input, bool proof)
    {
        object result;
        try { result = proof ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input); }
        catch (OverflowException) { return (1, 0); }
        catch (DivideByZeroException) { return (2, 0); }
        catch (ArgumentOutOfRangeException) { return (3, 0); }
        catch (ContractException) { return (4, 0); }
        catch (InvalidDataException) { return (5, 0); }
        return (0, result is bool b ? (b ? 1 : 0) : unchecked((long)Integral.Number(result)));
    }

    private static void Inspect(byte[] image, byte[]? expected)
    {
        using var pe = new PEReader(new MemoryStream(image, writable: false));
        var metadata = pe.GetMetadataReader();
        if (metadata.MethodDefinitions.Count != 1 || metadata.MemberReferences.Count != 0 ||
            metadata.FieldDefinitions.Count != (expected == null ? 0 : 1))
            throw new Exception("Expected a standalone numeric kernel with only the demanded column.");
        if (expected == null) return;
        var field = metadata.GetFieldDefinition(metadata.FieldDefinitions.Single());
        int rva = field.GetRelativeVirtualAddress();
        if (field.Attributes != (FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly |
            FieldAttributes.HasFieldRVA) || rva == 0 ||
            !pe.GetSectionData(rva).GetContent(0, expected.Length).AsSpan().SequenceEqual(expected))
            throw new Exception("Unexpected CIL column contents or visibility.");
    }

    internal static void Run()
    {
        foreach (var (source, cases) in Vectors())
        {
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(source.Write()));
            byte[] image = Cil.EmitNumeric(plan), wasm = NumericWasm.Emit(plan);
            if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(plan)) || !wasm.AsSpan().SequenceEqual(NumericWasm.Emit(plan)))
                throw new Exception("Unstable numeric column image.");
            if (plan.Body.Steps is [_, { Activity.Bytes: not null } literal, var read])
                Inspect(image, read.Activity.Name.StartsWith("ColumnGet.", StringComparison.Ordinal) &&
                    cases.Any(c => c.Status == 0) ? literal.Activity.Bytes!.ToArray() : null);
            var method = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<Kernel>();
            if (method([1L << 32], out long invalid) != 5 || invalid != 0)
                throw new Exception("Column index truncated before ABI validation.");
            foreach (var (input, status, value) in cases)
            {
                if (Reference(plan, input, false) != (status, value) || Reference(plan, input, true) != (status, value))
                    throw new Exception($"Column reference mismatch at {plan.Body.Result} for input {input}.");
                int error = method([input], out long actual);
                if ((error, actual) != (status, value))
                    throw new Exception($"Column input {input} gave ({error},{actual}), expected ({status},{value}).");
            }
        }

        // Dynamic byte sources and unrepresentable observations of edited
        // columns remain unsupported, even in dormant activities.
        byte[] empty = OwnedColumn.Empty("int");
        foreach (var unsupported in new ScalarPlan[]
        {
            Read("text", OwnedColumn.Empty("text"), true),
            new(Plan.Create([Input with { Type = "bytes" },
                new(2, Form.Apply, "ColumnCount.int", "int", [1], [], [])], 2)),
            new(Plan.Create([Input, Data(2, empty), Data(3, OwnedColumn.Empty("uint")),
                new(4, Form.Select, "Select", "bytes", [1, 2, 3], [], []),
                new(5, Form.Apply, "ColumnGet.int", "int", [4, 1], [], [])], 5)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Apply, "Slice", "view", [2, 1, 1], [], []),
                new(4, Form.Apply, "Retain", "bytes", [3], [], []),
                new(5, Form.Apply, "ColumnCount.int", "int", [4], [], [])], 5)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
                new(4, Form.Apply, "Copy", "bytes", [3], [], []),
                new(5, Form.Apply, "Require", "bytes", [1, 4], [], []),
                new(6, Form.Apply, "ByteCount", "int", [5], [], [])], 1)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
                new(4, Form.Select, "Select", "bytes", [1, 2, 3], [], []),
                new(5, Form.Apply, "ColumnCount.char", "int", [4], [], [])], 5)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Constant, "Const", "char", [], [], [], Literal: 65),
                new(4, Form.Apply, "ColumnAppend.char", "bytes", [2, 3], [], []),
                new(5, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
                new(6, Form.Select, "Select", "bytes", [1, 4, 5], [], [])], 1)),
            // Matching extents cannot hide a changed base, even on a
            // dormant joined value. Matching bases cannot erase raw uses.
            new(Plan.Create([Input, Data(2, ArrayBytes("int", 4, 1)), Data(3, ArrayBytes("int", 4, 2)),
                new(4, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 1], [], []),
                new(5, Form.Select, "Select", "bytes", [1, 4, 3], [], [])], 1)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 1], [], []),
                new(4, Form.Select, "Select", "bytes", [1, 3, 2], [], []),
                new(5, Form.Apply, "ByteCount", "int", [4], [], [])], 5)),
            new(Plan.Create([Input, Data(2, empty),
                new(3, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 1], [], []),
                new(4, Form.Apply, "ColumnCount.uint", "int", [3], [], [])], 4))
        })
            foreach (var emit in new Func<ScalarPlan, byte[]>[] { Cil.EmitNumeric, NumericWasm.Emit })
                try { emit(unsupported); throw new Exception("Unsupported column deployment accepted."); }
                catch (InvalidDataException e) when (e.Message.Contains("GV3010")) { }
    }
}
