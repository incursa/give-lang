// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private delegate int Reduce(byte[][] buffers, out int result);

    private static string Example(string name) => File.ReadAllText($"Experiments/ArrayFusionChecks/{name}.gv");

    private static EntryPackage Package(string source, string entry, bool binary = false)
    {
        List<SourceText> files = [new(source, "Application.gv")];
        if (binary)
            foreach (string file in new[] { "BitOperations", "Endian", "TypedEndian", "Reinterpret" })
                files.Add(new(File.ReadAllText($"Experiments/TypesBcl/Binary/{file}.gv"), file + ".gv"));
        return new GivePackage([.. files], entries: [entry]).Model;
    }

    internal static void Arrays()
    {
        var random = new Random(718);
        byte[] Data(int n)
        {
            byte[] data = new byte[n];
            random.NextBytes(data);
            return data;
        }

        byte[][] samples = [[], [1], [0], [255], [0, 11, 12, 13, 20, 21, 128, 255], [12, 13],
            Data(15), Data(16), Data(31), Data(32), Data(63), Data(64), Data(131), [1, 2, 3], []];
        int capacity = ColumnOperation.Capacity("int");
        var scale = Example("Scale");
        var tickets = Example("Tickets");
        var values = samples.Select(b => new[] { b }).ToArray();
        Check("scale", Package(scale, "SetOps.main"), values, (capacity, 2, 0, 4 * capacity), (capacity + 1, 2, 5, 0));
        Check("serial", Package(scale.Replace("public int main", "public serial int main"), "SetOps.main"), values);
        Check("divide", Package(scale.Replace("total + values[i]", "total + (100 / values[i])"), "SetOps.main"),
            values, (capacity + 1, 0, 5, 0));
        Check("overflow", Package(scale.Replace("* 2", "* 1000000"), "SetOps.main"), values);
        Check("direct", Package(Example("Direct"), "Admissions.main"), values,
            (Monad.Runtime.Library.MaxUnits, 12, 0, 7 + 61 * Monad.Runtime.Library.MaxUnits),
            (Monad.Runtime.Library.MaxUnits + 1, 0, 5, 0));
        Check("signal", Package(Example("Signal"), "Radio.main"), values,
            (capacity + 1, 255, 0, 7), (capacity + 1, 0, 5, 0));
        Check("tickets", Package(tickets, "Admissions.main"), values);
        const string code = "return Total(Prices(Paying(ages)));";
        Check("shared", Package(tickets.Replace(code, "var k = Paying(ages); return Total(Prices(k)) + Total(k);"),
            "Admissions.main"), values);
        Check("observed", Package(tickets.Replace(code,
            "var prices = Prices(Paying(ages)); return Total(prices) + Count(prices);"), "Admissions.main"), values);

        var bits = Example("Bitset");
        byte[][][] words = [
            [[], [], [], []], [[1], [], [], []], [[1], [2], [], []],
            [[128, 1, 2, 4, 8, 16, 32, 64], [128, 0, 2, 0, 0, 0, 0, 64], [], []],
            [Data(16), Data(16), Data(32), Data(32)], [Data(64), Data(64), Data(8), Data(9)],
            [Data(128), Data(128), Data(64), Data(64)], [[], [], [], []]
        ];
        Check("words", Package(bits, "SetOps.main", true), words);
        Check("mixed", Package(bits.Replace("LE(left", "BE(left"), "SetOps.main", true), words);
        Check("stored", Package(bits.Replace("public int main", "public serial int main"), "SetOps.main", true), words);

        foreach (var invalid in new[]
        {
            Package(scale.Replace("values[i]", "values[i + 1]"), "SetOps.main"),
            Package(tickets.Replace("age * 3 + 25", "age * 10000000"), "Admissions.main"),
            Package(tickets.Replace("age >= 12", "120 / age > 2"), "Admissions.main"),
            Package(bits.Replace("i * 8", "i * 4"), "SetOps.main", true),
            Package("namespace Test; public int main(int n) { return n; }", "Test.main")
        })
        {
            Refuse(() => NumericWasm.EmitArrays(invalid));
            Refuse(() => Cil.EmitArrays(invalid));
        }
    }

    private static void Check(string name, EntryPackage original, byte[][][] samples,
        params (int Length, byte Fill, int Status, int Value)[] limits)
    {
        var package = EntryPackage.Read(original.Write());
        var runner = new EntryRunner(package.Link(package.Exports, [])[package.Exports.Single()],
            (_, _) => throw new Exception("Unexpected host operation."));
        byte[] wasm = NumericWasm.EmitArrays(package);
        if (!wasm.SequenceEqual(NumericWasm.EmitArrays(original))) throw new Exception($"Unstable {name} image.");
        var reduce = Assembly.Load(Cil.EmitArrays(package)).GetType("Give.Generated.Arrays")!
            .GetMethod("Run")!.CreateDelegate<Reduce>();
        var vectors = new List<object>();
        foreach (var buffers in samples)
        {
            int status = 0, value = 0;
            try { value = (int)runner.RunChecked([.. buffers.Cast<object>()]); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { status = (int)failure + 1; }
            int actual = reduce(buffers, out int result);
            if ((actual, result) != (status, value))
                throw new Exception($"{name} CIL {(actual, result)} vs checked {(status, value)}.");
            vectors.Add(new { buffers, status, value });
        }
        // Compare the large capacity boundaries to independent answers
        // without constructing a persistent checked array on every append.
        foreach (var (length, fill, status, value) in limits)
        {
            byte[] bytes = new byte[length];
            Array.Fill(bytes, fill);
            int actual = reduce([bytes], out int result);
            if ((actual, result) != (status, value)) throw new Exception($"CIL {name} limit {length} failed.");
            vectors.Add(new { length, fill, status, value });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, vectors }));
    }
}
