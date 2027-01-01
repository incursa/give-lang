// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;

internal static class FrozenCilChecks
{
    private const int Chunk = 2 << 20;
    private delegate int Kernel(long[] input, out long value);

    internal static void Run()
    {
        var plan = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "record.Query.data.bytes.i.int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Field.0", "bytes", [1], [], []),
            new(3, Form.Apply, "Field.1", "int", [1], [], []),
            new(4, Form.Apply, "ByteAt", "int", [2, 3], [], [])
        ], 4));
        Check(plan, 0, 0);
        Check(plan, Chunk, 0);
        Check(plan, 2 * Chunk, 0);
        Check(plan, 2 * Chunk + 17, 13);
        Check(plan, 8 * Chunk, 0);
    }

    private static void Check(ScalarPlan plan, int length, int start)
    {
        // A window with unequal margins catches accidental reads of the backing
        // blob. Vary the high index bits so selecting a wrong chunk is visible.
        var bytes = new byte[start + length + (start == 0 ? 0 : 7)];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(128 + 13 * i + 37 * (i / Chunk));
        var blob = new FrozenBlob(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using var frame = new MemoryStream();
        var index = FrozenTable.Create(frame, [new(blob, FrozenReference.RawBytesTypeId, start, length)],
            _ => new MemoryStream(bytes, writable: false), new());
        frame.Position = 0;
        var table = FrozenTable.Load(frame, index.Pin, new());
        var reader = FrozenReader.Create(plan, index);
        byte[] image = Cil.EmitNumeric(reader, table, reader.Pin);
        if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(reader, table, reader.Pin)))
            throw new Exception("Nondeterministic frozen CIL.");
        Inspect(image, bytes.AsSpan(start, length));

        var assembly = Assembly.Load(image);
        if (assembly.GetExportedTypes() is not [{ FullName: "Give.Generated.Numeric" } api])
            throw new Exception("Leaked a frozen CIL data type.");
        var run = api.GetMethod("Run")!.CreateDelegate<Kernel>();
        void Expect(long i)
        {
            bool valid = (ulong)i < (ulong)length;
            int actual = run([i], out long result);
            if (actual != (valid ? 0 : 5) || result != (valid ? bytes[start + (int)i] : 0))
                throw new Exception($"Frozen CIL length {length} index {i} gave ({actual},{result}).");
        }
        for (int boundary = 0; boundary < length; boundary += Chunk)
        {
            Expect(boundary - 1);
            Expect(boundary);
            Expect(boundary + 1);
        }
        Expect(length - 1);
        Expect(length);
        Expect((1L << 32) + 1);
        Expect(long.MinValue);
        Expect(long.MaxValue);
    }

    private static void Inspect(byte[] image, ReadOnlySpan<byte> expected)
    {
        using var pe = new PEReader(new MemoryStream(image, writable: false));
        var metadata = pe.GetMetadataReader();
        if (metadata.MethodDefinitions.Count != 1 || metadata.MemberReferences.Count != 0 ||
            metadata.FieldDefinitions.Count != (expected.Length + Chunk - 1) / Chunk)
            throw new Exception("Expected one standalone kernel with private chunks.");
        foreach (var handle in metadata.FieldDefinitions)
        {
            var field = metadata.GetFieldDefinition(handle);
            int rva = field.GetRelativeVirtualAddress();
            int length = Math.Min(Chunk, expected.Length);
            if (field.Attributes != (FieldAttributes.Private | FieldAttributes.Static |
                FieldAttributes.InitOnly | FieldAttributes.HasFieldRVA) || rva == 0 ||
                !pe.GetSectionData(rva).GetContent(0, length).AsSpan().SequenceEqual(expected[..length]))
                throw new Exception("Incorrect frozen CIL chunk.");
            expected = expected[length..];
        }
    }
}
