// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

internal static partial class TypedChecks
{
    private delegate int BrowserKernel(long[] input, out long result);

    private static void IntegerCases(Action<string, EntryPackage, object[][], bool> check)
    {
        static EntryPackage Source(string code) => Package("namespace Sample; " + code, BrowserEntry);
        static object[][] Args(params int[] samples) => samples.Select(n => new object[] { n }).ToArray();
        var values = Args(int.MinValue, -65537, -32769, -32768, -129, -128, -2, -1, 0, 1, 2, 63,
            126, 127, 128, 255, 256, 32767, 32768, 65534, 65535, 65536, int.MaxValue);
        void Numeric(string name, string expression, object[][]? inputs = null) =>
            check(name, Source($"public int main(int n){{return {expression};}}"), inputs ?? values, true);
        void Bytes(string name, string expression, object[][]? inputs = null) =>
            check(name, Source("public bytes main(int n){var value=" + expression + ";return Utf8($\"{value}\");}"),
                inputs ?? values, false);
        foreach (string type in new[] { "sbyte", "byte", "short", "ushort", "uint", "long", "ulong" })
        {
            int width = Integral.Width(type);
            var indices = Args(int.MinValue, -1, 0, 1, 2, width / 2, width - 1, width, width + 1, int.MaxValue);
            string n = $"({type})n", one = $"({type})1", high = $"(({type})1<<{width-1})";
            string low = $"(({type})13)";
            Numeric(type + "-cast", $"(int)({n})");
            Numeric(type + "-add", $"(int)({n}+{one})");
            Numeric(type + "-subtract", $"(int)({n}-{one})");
            Numeric(type + "-multiply", $"(int)({n}*({type})3)");
            Numeric(type + "-divide", $"(int)({low}/{n})");
            Numeric(type + "-remainder", $"(int)({low}%{n})");
            Numeric(type + "-compare", $"if({n} < {low}){{3}}else{{7}}");
            Numeric(type + "-high-compare", $"if({n} >= {high}){{3}}else{{7}}");
            Numeric(type + "-replace", $"(int)({low}.WithBit(n,1))", indices);
            Numeric(type + "-index", $"(int){high}[^n]", indices);
            Numeric(type + "-negate", $"(int)(~{n})");
            Numeric(type + "-bitwise", $"(int)(({n}^{one})&{low})");
            Numeric(type + "-shift", $"(int)({high}>>n)", indices);
            Numeric(type + "-unsigned-shift", $"(int)({high}>>>n)", indices);
            Numeric(type + "-rotate", $"(int)RotateRight({low},n)", indices);
            Numeric(type + "-rotate-left", $"(int)RotateLeft({high}|{one},n)", indices);
            Bytes(type + "-format", $"({n}|{high})");
            Bytes(type + "-format-bits", $"(~({type})0).WithBit(^n,0)", indices);
        }
        var limits = Args(int.MinValue, -3, -2, -1, 0, 1, 2, 3, int.MaxValue);
        const string min = "(1L<<63)", max = "9223372036854775807L", all = "18446744073709551615UL";
        Bytes("long-min", $"{min}+(long)n", limits);
        Bytes("long-max", $"{max}-(long)n", limits);
        Bytes("long-divide", $"{min}/(long)n", limits);
        Bytes("long-mod", $"{min}%(long)n", limits);
        Bytes("long-product", $"{min}*(long)n", limits);
        Bytes("long-negative-product", $"(long)n*{min}", limits);
        Bytes("ulong-wrap-add", $"{all}+(ulong)n", limits);
        Bytes("ulong-wrap-sub", $"(ulong)n-{all}", limits);
        Bytes("ulong-product", $"{all}*(ulong)n", limits);
        Bytes("ulong-divide", $"{all}/(ulong)n", limits);
        Bytes("ulong-remainder", $"{all}%(ulong)n", limits);
        Bytes("uint-product", "4294967295U*(uint)n", limits);
        Bytes("ulong-to-long", $"(long)({all}>>(int)n)", Args(0, 1, 32, 63, 64));
        Bytes("long-to-ulong", "(ulong)((long)n-1L)", limits);
        Numeric("ulong-as-index", $"(int)1UL[{all}-(ulong)n]", limits);
        Numeric("uint-as-index", "(int)1U[^(uint)n]", Args(-1, 0, 1, 2, 31, 32, 33));
        Numeric("narrow-long", "(int)((long)n*2147483648L)", limits);
        Numeric("narrow-ulong", "(int)(1UL<<n)", Args(-1, 0, 1, 30, 31, 32, 63, 64));
        Numeric("wide-char", "(int)(char)(1UL<<n)", Args(-1, 0, 7, 16, 20, 21, 32, 63, 64));
        Numeric("wide-bit", "(int)(bit)(1UL<<n)", Args(-1, 0, 1, 32, 63, 64));
        Numeric("signed-char", "(int)(char)(long)n", Args(-1, 0, 65, 0xd800, 0xdfff, 0x10ffff, 0x110000));
        check("wide-default", Source("public int main(int n){return (int)Attempt(18L/(long)n).value;}"),
            limits, false);
        check("wide-optional", Source("public int main(int n){return (int)Optional(n>=0,(ulong)n).value;}"),
            limits, false);
        check("wide-overflow", Source("public int main(int n){return Attempt((1L<<63)/(long)n).error;}"),
            limits, false);
        check("wide-record", Source("""
            record Row { ushort key; long amount; }
            record Envelope { ulong id; Row row; uint flags; }
            int Read(Envelope item) { return (int)(item.row.amount/(long)item.row.key); }
            public int main(int n) {
                return Read(Envelope((ulong)(1/0),Row((ushort)n,4294967296L),0U));
            }
            """), values, false);
    }
}
