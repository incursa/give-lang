// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Monad.Computation;
using Monad.Library;

internal static partial class NumericChecks
{
    private static void CilTableChecks()
    {
        static Activity Data(int id, byte[] bytes) =>
            new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };
        static ScalarPlan Lookup(byte[] bytes) => new(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            Data(2, bytes),
            new(3, Form.Apply, "ByteAt", "int", [2, 1], [], [])
        ], 3));

        // Equal contents in distinct objects must share storage. A different
        // table of the same length can share a layout, never the payload.
        byte[] a = [0, 128, 255], b = [254, 0, 17], c = [33, 49, 192, 15];
        var mixed = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            Data(2, a), Data(3, b), Data(4, a), Data(5, c),
            new(6, Form.Apply, "ByteAt", "int", [2, 1], [], []),
            new(7, Form.Apply, "ByteAt", "int", [3, 1], [], []),
            new(8, Form.Apply, "ByteAt", "int", [4, 1], [], []),
            new(9, Form.Apply, "ByteAt", "int", [5, 1], [], []),
            new(10, Form.Apply, "Add", "int", [6, 7], [], []),
            new(11, Form.Apply, "Sub", "int", [8, 9], [], []),
            new(12, Form.Apply, "Add", "int", [10, 11], [], [])
        ], 12));
        var combined = Load(mixed, a, b, c);
        for (int i = 0; i < a.Length; i++)
            Expect(combined, i, 0, 2 * a[i] + b[i] - c[i]);

        // Exercise every octet and the largest valid offset without changing
        // the one-cell ABI. An empty table must never request a zero-sized RVA.
        var full = new byte[TextConstants.MaxBodyBytes];
        for (int i = 0; i < full.Length; i++) full[i] = (byte)i;
        var read = Load(Lookup(full), full);
        for (int i = 0; i < 256; i++) Expect(read, i, 0, i);
        Expect(read, full.Length - 1, 0, 255);
        foreach (long i in new long[] { -1, full.Length, (1L << 32) + 1, long.MinValue, long.MaxValue })
            Expect(read, i, 5, 0);
        Expect(Load(Lookup([])), 0, 5, 0);

        static void Expect(Kernel kernel, long index, int status, long expected)
        {
            int actual = kernel([index], out long value);
            if (actual != status || value != expected)
                throw new Exception($"CIL table index {index} gave ({actual},{value}), expected ({status},{expected}).");
        }

        static Kernel Load(ScalarPlan plan, params byte[][] data)
        {
            byte[] image = Cil.EmitNumeric(plan);
            if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(plan)))
                throw new Exception("Nondeterministic CIL table image.");
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            var metadata = pe.GetMetadataReader();
            if (metadata.MethodDefinitions.Count != 1 || metadata.MemberReferences.Count != 0 ||
                metadata.FieldDefinitions.Count != data.Length)
                throw new Exception("Expected one kernel and one field per distinct table.");
            var run = metadata.GetMethodDefinition(metadata.MethodDefinitions.Single());
            var il = pe.GetMethodBody(run.RelativeVirtualAddress).GetILContent().AsSpan();
            int index = 0;
            foreach (var handle in metadata.FieldDefinitions)
            {
                var field = metadata.GetFieldDefinition(handle);
                int rva = field.GetRelativeVirtualAddress();
                byte[] bytes = data[index++];
                if (field.Attributes != (FieldAttributes.Private | FieldAttributes.Static |
                    FieldAttributes.InitOnly | FieldAttributes.HasFieldRVA) || rva == 0 ||
                    !pe.GetSectionData(rva).GetContent(0, bytes.Length).AsSpan().SequenceEqual(bytes))
                    throw new Exception("Expected immutable private data in the generated assembly.");

                // Check the byte load itself, independently of the observed values.
                byte[] load = [(byte)OpCodes.Conv_I.Value, (byte)OpCodes.Ldsflda.Value, 0, 0, 0, 0,
                    (byte)OpCodes.Add.Value, (byte)OpCodes.Ldind_U1.Value, (byte)OpCodes.Conv_U8.Value];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(load.AsSpan(2), MetadataTokens.GetToken(handle));
                if (il.IndexOf(load) < 0) throw new Exception("Missing direct CIL table read.");
            }

            var assembly = Assembly.Load(image);
            if (assembly.GetExportedTypes() is not [{ FullName: "Give.Generated.Numeric" } api])
                throw new Exception("Leaked a CIL table helper type.");
            return api.GetMethod("Run")!.CreateDelegate<Kernel>();
        }
    }
}
