// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PortableChecks
{
    public static void Test()
    {
        string examples = FindExamples();
        GiveModule Load(string name)
        {
            string path = Path.Combine(examples, name + ".gv");
            var bytes = GiveModule.Create(name, SyntaxTree.ParseText(File.ReadAllText(path), path)).Write();
            return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        DecimalChecks(Load("Decimal"), File.ReadAllText(Path.Combine(examples, "RoundCents.gv")));
        UuidChecks(Load("Uuid"), File.ReadAllText(Path.Combine(examples, "Normalize.gv")));
        Console.WriteLine("PASS Give decimal and UUID modules, checked and proof-guided execution");
    }

    private static string FindExamples()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string path = Path.Combine(dir.FullName, "examples", "give");
                if (File.Exists(Path.Combine(path, "Normalize.gv"))) return path;
            }
        throw new DirectoryNotFoundException("Expected examples/give in the checkout.");
    }

    private static ScalarPlan Link(GiveModule module, string consumer)
    {
        var tree = SyntaxTree.ParseText(consumer);
        var result = module.Link(tree).Plan();
        if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
            throw new InvalidOperationException($"{module.Name}: " +
                string.Join(", ", result.Diagnostics.Select(d => module.Format(tree, d))));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    }

    private static void DecimalChecks(GiveModule module, string roundCents)
    {
        // Decimal division by these powers of ten is exact for every signed
        // 64-bit coefficient. The host rounds once, independently of Give.
        var cents = Link(module, roundCents);
        for (long n = -1025; n <= 1025; n++)
            Check(cents, n, (long)decimal.Round(n / 10m, 0, MidpointRounding.ToEven));
        foreach (long n in new[] { long.MinValue, long.MinValue + 3, long.MaxValue - 2, long.MaxValue })
            Check(cents, n, (long)decimal.Round(n / 10m, 0, MidpointRounding.ToEven));

        var down = Link(module, "long main(long x){return Rescale(Decimal(x,18),0).coefficient;}");
        const long unit = 1_000_000_000_000_000_000L;
        foreach (long n in new[] { long.MinValue, -5 * unit / 2, -unit / 2 - 1, -unit / 2, -unit / 2 + 1, 0,
                     unit / 2 - 1, unit / 2, unit / 2 + 1, 3 * unit / 2, 5 * unit / 2, long.MaxValue })
            Check(down, n, (long)decimal.Round(n / (decimal)unit, 0, MidpointRounding.ToEven));

        var up = Link(module, "long main(long x){return Rescale(Decimal(x,0),18).coefficient;}");
        foreach (long n in new long[] { -9, 0, 9 }) Check(up, n, n * unit);
        foreach (long n in new long[] { -10, 10 }) Check(up, n, typeof(OverflowException));

        var scale = Link(module, "int main(int x){return Rescale(Decimal(1,0),x).scale;}");
        var input = Link(module, "long main(int x){return Rescale(Decimal(1,x),0).coefficient;}");
        foreach (int n in new[] { -1, 19, int.MinValue, int.MaxValue })
        {
            Check(scale, n, typeof(ContractException));
            Check(input, n, typeof(ContractException));
        }
        foreach (int n in new[] { 0, 1, 18 }) Check(scale, n, n);

        var add = Link(module, "long main(long x){return AddSameScale(Decimal(x,2),Decimal(1,2)).coefficient;}");
        Check(add, long.MinValue, long.MinValue + 1);
        Check(add, -1L, 0L);
        Check(add, long.MaxValue, typeof(OverflowException));
        var same = Link(module, "long main(int x){return AddSameScale(Decimal(4,x),Decimal(-4,2)).coefficient;}");
        Check(same, 2, 0L);
        foreach (int n in new[] { -1, 0, 3, 19 }) Check(same, n, typeof(ContractException));
    }

    private static void UuidChecks(GiveModule module, string normalize)
    {
        var text = Link(module, normalize);
        var binary = Link(module, "bytes main(text x){return ParseUuid(x).canonical;}");
        var identity = Link(module, "bytes main(bytes x){return Canonical(Identifier(x));}");
        var octets = Convert.FromHexString("00112233445546778899AABBCCDDEEFF");
        for (int version = 0; version < 16; version++)
        for (int variant = 0; variant < 4; variant++)
        {
            octets[6] = (byte)(version * 16 + 6);
            octets[8] = (byte)(variant * 64 + 8);
            var canonical = new Guid(octets, bigEndian: true).ToString("D");
            if (variant == 2 && version is 4 or 7)
            {
                Check(text, canonical.ToUpperInvariant(), canonical);
                Check(binary, canonical, octets);
                Check(identity, octets, octets);
            }
            else
            {
                Check(text, canonical, typeof(ContractException));
                Check(identity, octets, typeof(ContractException));
            }
        }

        // Keep the version and variant fixed while varying all low payload bits.
        foreach (int version in new[] { 4, 7 })
        for (int n = 0; n < 64; n++)
        {
            octets[6] = (byte)(version * 16 + n % 16);
            octets[8] = (byte)(128 + n);
            string canonical = new Guid(octets, bigEndian: true).ToString("D");
            Check(binary, canonical, octets);
            Check(text, canonical.ToUpperInvariant(), canonical);
        }
        foreach (int n in new[] { 0, 6, 8, 15, 17, 32 })
            Check(identity, new byte[n], typeof(ContractException));
        const string valid = "00112233-4455-4677-8899-aabbccddeeff";
        foreach (string input in new[] { "", valid[1..], valid + "0", valid.Replace("-", ""), valid.Replace('-', '_') })
            Check(text, input, typeof(ContractException));
        foreach (string input in new[] { "g" + valid[1..], "-" + valid[1..], " " + valid[1..], "é" + valid[2..] })
            Check(text, input, typeof(InvalidDataException));
    }

    // Use exception types only for expected failures. Any other fault escapes.
    private static void Check(ScalarPlan plan, object input, object expected)
    {
        foreach (bool checkedMode in new[] { true, false })
        {
            object actual;
            object argument = input is byte[] data ? data.ToArray() : input;
            try { actual = checkedMode ? ScalarRunner.RunChecked(plan, argument) : ScalarRunner.Run(plan, argument); }
            catch (Exception e) when (expected is Type fault && e.GetType() == fault) { continue; }
            if (actual is byte[] bytes && expected is byte[] reference && bytes.SequenceEqual(reference)) continue;
            if (!expected.Equals(actual))
                throw new InvalidOperationException($"Input {input}, checked={checkedMode}: expected {expected}, got {actual}.");
        }
    }
}
