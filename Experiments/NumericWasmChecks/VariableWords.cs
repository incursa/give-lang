// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class TypedChecks
{
    private static readonly string words = File.ReadAllText("Experiments/TypesBcl/Binary/VarInt.gv");

    private static ScalarPlan LinkWords(string source, string? library = null)
    {
        var binary = GiveModule.Create("Give.Binary", [new SourceText(library ?? words, "VarInt.gv")]);
        var tree = SyntaxTree.ParseGiveText(new SourceText("namespace Test; import Give.Binary; " + source, "Test.gv"));
        var result = binary.Link(tree).Plan();
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static void WordReaders()
    {
        const string wide = "public VarUInt64 main(bytes b) { return ReadVarUInt64(b, 0); }";
        const string narrow = "public VarUInt32 main(bytes b) { return ReadVarUInt32(b, 0); }";
        const string pair = """
            public record Header { int tag; uint count; ulong size; int next; }
            public Header main(bytes b) {
                var tag = b[0];
                var a = ReadVarUInt32(b, 1);
                var z = ReadVarUInt64(b, a.next);
                return Header(tag, a.value, z.value, z.next);
            }
            """;
        List<byte[]> samples = [[], [0], [127], [128], [128, 0], [128, 1], [255, 0], [255, 255, 1, 3]];
        // Exercise every last group, including excess high bits, redundant
        // zero and continuation past the declared width.
        foreach (int width in new[] { 5, 10 })
            for (int last = 0; last < 256; last++)
                samples.Add([.. Enumerable.Repeat((byte)255, width - 1), (byte)last, 3]);
        // Check the specialization decision independently of execution. A
        // changed decoder must keep its own checked loop on both targets.
        var reader = typeof(NumericWasm).Assembly.GetType("Monad.Library.VarIntLowering", true)!
            .GetMethod("Reader", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("Expected the variable-word reader matcher.");
        void Check(string name, ScalarPlan plan, bool canonical, byte[][] inputs)
        {
            if ((reader.Invoke(null, [plan]) != null) != canonical)
                throw new Exception($"Unexpected variable-word specialization for {name}.");
            VerifyRecord(name, plan, inputs);
        }

        samples.AddRange([[1], [255, 127]]);
        Check("u32", LinkWords(narrow), true, samples.ToArray());
        Check("u64", LinkWords(wide), true, samples.ToArray());
        Check("different-terminal", LinkWords(wide, words.Replace("octet != 0", "octet != 1")), false, samples.ToArray());
        var random = new Random(382);
        List<byte[]> frames = [[], [7], [7, 0], [7, 1, 0], [7, 128, 1, 255, 1, 22]];
        for (int i = 0; i < 100; i++)
        {
            byte[] frame = new byte[random.Next(20)];
            random.NextBytes(frame);
            frames.Add(frame);
        }
        frames.AddRange([[42], [42, 3], [42, 3, 7], [42, 128, 1], [42, 128, 0]]);
        Check("header", LinkWords(pair), true, frames.ToArray());
        Check("repeated-start", LinkWords(pair.Replace("b, a.next", "b, 1")), false, frames.ToArray());
    }

    private static void WordWriters()
    {
        const string wide = "public bytes main(ulong n) { return WriteVarUInt64(n); }";
        const string narrow = "public bytes main(uint n) { return WriteVarUInt32(n); }";
        var values = new SortedSet<ulong> { 0, 1, uint.MaxValue, ulong.MaxValue };
        for (int bits = 7; bits < 64; bits += 7)
        {
            values.Add((1UL << bits) - 1);
            values.Add(1UL << bits);
        }
        VerifyWriter("write64", LinkWords(wide), values.Cast<object>().ToArray());
        VerifyWriter("write32", LinkWords(narrow), values.Where(n => n <= uint.MaxValue)
            .Select(n => (object)(uint)n).ToArray());
        VerifyWriter("changed", LinkWords(wide, words.Replace("payload | 128", "payload | 64")), 128UL, 300UL);
    }
}
