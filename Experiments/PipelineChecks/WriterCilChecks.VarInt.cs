// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class WriterCilChecks
{
    private static void VariableWords()
    {
        var library = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "binary", "VarInt.gv"));
        ScalarPlan Link(string main, string? custom = null)
        {
            var binary = GiveModule.Create("Give.Binary", [new SourceText(custom ?? library, "Numbers.gv")]);
            var source = new SourceText("namespace Test; import Give.Binary; " + main, "Client.gv");
            var result = binary.Link(SyntaxTree.ParseGiveText(source)).Plan();
            return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        }

        const string read = "public VarUInt64 main(bytes b){return ReadVarUInt64(b,0);}";
        const string write = "public bytes main(ulong n){return WriteVarUInt64(n);}";
        var wide = Link(write);
        var narrow = Link("public bytes main(uint n){return WriteVarUInt32(n);}");
        var write64 = Emit(wide, compact: true).CreateDelegate<Write<ulong>>();
        var write32 = Emit(narrow, compact: true).CreateDelegate<Write<uint>>();
        List<byte[]> samples = [[], [128], [128, 0], [255, 0], [128, 128, 0]];
        for (int bits = 0; bits < 64; bits++)
        {
            var n = 1UL << bits;
            foreach (ulong v in new[] { n - 1, n, n + 1, n | (n - 1) })
            {
                ulong rest = v;
                var digits = new List<byte>();
                do
                {
                    var digit = rest % 128;
                    rest /= 128;
                    digits.Add((byte)(digit + (rest > 0 ? 128UL : 0UL)));
                } while (rest != 0);
                Compare(wide, write64, v, v, 0, [.. digits]);
                if (v <= uint.MaxValue) Compare(narrow, write32, (uint)v, (uint)v, 0, [.. digits]);
                samples.Add([.. digits, 255]);
                samples.Add([.. digits.Take(digits.Count - 1)]);
            }
        }
        // Every high group, including excessive significant bits and a
        // continuation set on the final permitted octet.
        foreach (int width in new[] { 5, 10 })
            for (int b = 0; b <= 255; b++)
                samples.Add([.. Enumerable.Repeat((byte)255, width - 1), (byte)b, 1]);
        SpanRecordChecks.Verify(Link(read), [.. samples], 1);
        SpanRecordChecks.Verify(Link("public VarUInt32 main(bytes b){return ReadVarUInt32(b,0);}"), [.. samples], 1);

        const string pair = """
            public record Parts { int kind; uint count; ulong size; int next; }
            public Parts main(bytes b) {
                var kind = b[0];
                var a = ReadVarUInt32(b,1);
                var z = ReadVarUInt64(b,a.next);
                return Parts(kind,a.value,z.value,z.next);
            }
            """;
        var random = new Random(318);
        for (int i = 0; i < 500; i++)
        {
            var bytes = new byte[random.Next(20)];
            random.NextBytes(bytes);
            samples.Add(bytes);
        }
        SpanRecordChecks.Verify(Link(pair), [.. samples], 3);
        // No intrinsic name or unchecked claim can override the body.
        SpanRecordChecks.Verify(Link(read.Replace("ReadVarUInt64", "Number"),
            library.Replace("ReadVarUInt64", "Number")), [[129, 1]], 1);
        // Changed bodies must take the ordinary checked loop. These inputs
        // distinguish each change from the canonical decoder's behavior.
        SpanRecordChecks.Verify(Link(read, library.Replace("octet != 0", "octet != 1")),
            [[128, 0], [128, 1], [128], [1]]);
        SpanRecordChecks.Verify(Link(read, library.Replace("10, 1)", "10, 3)")),
            [[.. Enumerable.Repeat((byte)128, 9), 2], [.. Enumerable.Repeat((byte)128, 9), 4], [1]]);
        SpanRecordChecks.Verify(Link(pair.Replace("b,a.next", "b,1")),
            [[42, 3, 7], [42, 128, 1], [42, 3], [42]]);
        var changed = Link(write, library.Replace("payload | 128", "payload | 64"));
        Compare(changed, Emit(changed).CreateDelegate<Write<ulong>>(), 128UL, 128UL, 0, [64, 1]);
    }
}
