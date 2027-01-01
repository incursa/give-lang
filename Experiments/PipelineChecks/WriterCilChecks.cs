// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class WriterCilChecks
{
    private delegate int Write<T>(T input, Span<byte> destination, out int written);
    private delegate int Constant(Span<byte> destination, out int written);

    internal static void Run()
    {
        VariableWords();
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Encode.gv"));
        var sensor = Compile(source);
        var method = Emit(sensor);
        Reject(() => Cil.EmitRecord(sensor));
        Reject(() => Cil.EmitNumeric(sensor));
        // Only the test needs late binding to the generated nominal input.
        typeof(WriterCilChecks).GetMethod(nameof(Sensor), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.GetParameters()[0].ParameterType).Invoke(null, [method, sensor]);

        // Length-prefixed decimal text. Both the count and the payload
        // demand the selected digits. Only a two-digit value needs division.
        var price = Compile("""
            namespace Shop;
            public bytes main(int amount) {
                var tens = Byte(48 + amount / 10);
                var digits = if (amount < 10) { Byte(48 + amount) }
                             else { ConcatBytes(tens, Byte(48 + amount % 10)) };
                return Require(amount >= 0 && amount < 100, ConcatBytes(Byte(ByteCount(digits)), digits));
            }
            """);
        var priceMethod = Emit(price);
        var ops = FixedEditCilChecks.Decode(priceMethod.GetMethodBody()!.GetILAsByteArray()!);
        if (ops.Count(op => op == OpCodes.Div) != 1) throw new Exception("Repeated digit computation.");
        var write = priceMethod.CreateDelegate<Write<int>>();
        foreach (int n in Enumerable.Range(-1, 102).Append(int.MinValue).Append(int.MaxValue).Append(13))
        {
            byte[]? digits = n is < 0 or >= 100 ? null : n < 10 ? [1, (byte)(48 + n)] :
                [2, (byte)(48 + n / 10), (byte)(48 + n % 10)];
            Compare(price, write, n, n, digits == null ? 4 : 0, digits);
        }

        // Competition between two faults, and a skipped fault. Give failures
        // precede capacity even when the caller supplies an empty span.
        foreach (bool reverse in new[] { false, true })
        {
            var plan = Compile("namespace Pair; public bytes main(int n) { " +
                "var x = Byte(n); var y = Byte(7 / (n - 256)); " +
                "return if(n == -1){Byte(99)}else{ConcatBytes(" + (reverse ? "y,x" : "x,y") + ")}; }");
            var pair = Emit(plan).CreateDelegate<Write<int>>();
            Compare(plan, pair, 256, 256, reverse ? 2 : 1, null);
            Compare(plan, pair, 255, 255, 1, null);
            Compare(plan, pair, -1, -1, 0, [99]);
            Compare(plan, pair, 1, 1, 0, reverse ? [0, 1] : [1, 0]);
        }

        var constant = Emit(Compile("namespace C; public bytes main(){return Byte(255);}")).CreateDelegate<Constant>();
        Span<byte> single = stackalloc byte[1];
        if (constant(default, out int count) != 6 || count != 0 ||
            constant(single, out count) != 0 || count != 1 || single[0] != 255)
            throw new Exception("Parameterless writer.");

        // A tiny graph can describe an oversized result by aliasing.
        var repeat = "namespace Repeat; public bytes main(int n){ var x0 = Byte(n);";
        for (int i = 1; i <= 8; ++i) repeat += $"var x{i}=ConcatBytes(x{i-1},x{i-1});";
        var full = Compile(repeat + "return x8;}");
        Compare(full, Emit(full).CreateDelegate<Write<int>>(), 231, 231, 0, Enumerable.Repeat((byte)231, 256).ToArray());
        Reject(() => Cil.EmitWriter(Compile(repeat + "return ConcatBytes(x8, x0);}")), "GV3011");
        Reject(() => Cil.EmitWriter(Compile("namespace X; public bytes main(bytes b){return b;}")));
        Reject(() => Cil.EmitWriter(Compile("namespace X; public int main(int n){return n;}")));
        Reject(() => Cil.EmitWriter(Compile("namespace X; public bytes main(int n){return Retain(Slice(Byte(n),0,1));}")));
    }

    private static void Sensor<T>(MethodInfo method, ScalarPlan plan)
    {
        var run = method.CreateDelegate<Write<T>>();
        foreach (int channel in new[] { -1, 0, 5, 127, 128 })
        foreach (ushort value in new ushort[] { 0, 255, 256, 65076, ushort.MaxValue })
        foreach (bool flag in new[] { true, false })
        foreach (int quality in new[] { 0, -1, 255, 256, int.MaxValue, 42 })
        {
            var request = new PublishedRecord("Sample", new Dictionary<string, object>
            {
                ["channel"] = channel, ["measurement"] = value, ["hasQuality"] = flag, ["quality"] = quality
            });
            var input = (T)Activator.CreateInstance(typeof(T), channel, value, flag, quality)!;
            int error = channel is < 0 or >= 128 ? 4 : flag && (uint)quality > 255 ? 1 : 0;
            byte[]? expected = error != 0 ? null : flag
                ? [(byte)(128 + channel), (byte)value, (byte)(value / 256), (byte)quality]
                : [(byte)channel, (byte)value, (byte)(value / 256)];
            Compare(plan, run, request, input, error, expected);
        }
    }

    private static void Compare<T>(ScalarPlan plan, Write<T> run, object argument, T input, int status, byte[]? expected)
    {
        byte[]? answer = null;
        int fault = 0;
        try { answer = (byte[])ScalarRunner.RunChecked(plan, argument); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { fault = 1 + (int)failure; }
        if (fault != status || !(answer ?? []).SequenceEqual(expected ?? []))
            throw new Exception($"Checked runner disagrees for {argument}: {fault} vs {status}.");

        int size = answer?.Length ?? 4;
        foreach (int length in new[] { size + 2, 0, size - 1, size })
        {
            byte[] buffer = Enumerable.Range(0, length + 7).Select(i => (byte)(i * 37)).ToArray();
            byte[] want = (byte[])buffer.Clone();
            int code = fault != 0 ? fault : length < size ? 6 : 0;
            if (code == 0) answer!.CopyTo(want, 3);
            int written = -1;
            int result = run(input, buffer.AsSpan(3, length), out written);
            if (result != code || written != (code == 0 ? size : 0) || !buffer.SequenceEqual(want))
                throw new Exception($"Writer {argument}, capacity {length}: expected {code}, got {result}, wrote {written}.");
        }
    }

    private static ScalarPlan Compile(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Encode.gv")));
        return analysis.Scalar ?? throw new Exception(string.Join(", ", analysis.Diagnostics));
    }

    private static MethodInfo Emit(ScalarPlan plan, bool compact = false)
    {
        byte[] image = Cil.EmitWriter(plan);
        if (!image.SequenceEqual(Cil.EmitWriter(ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(plan.Write())))))
            throw new Exception("Writer changed on plan reload.");
        var type = Assembly.Load(image).GetType("Give.Generated.Writer")!;
        var method = type.GetMethod("Run")!;
        var body = method.GetMethodBody()!;
        if (body.LocalVariables.Any(v => v.LocalType != typeof(long) && v.LocalType != typeof(int) &&
                v.LocalType != typeof(byte)) || type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static).Length != 0)
            throw new Exception("Unexpected writer storage.");
        byte[] il = body.GetILAsByteArray()!;
        int widths = 0, lengths = 0, indexers = 0, stores = 0, returnsAfterStore = 0;
        foreach (var (op, offset) in FixedEditCilChecks.Instructions(il))
        {
            if (op == OpCodes.Call)
            {
                var called = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset))!;
                if (compact && called.Equals(typeof(System.Numerics.BitOperations).GetMethod(
                    "LeadingZeroCount", [typeof(ulong)]))) { widths++; continue; }
                if (called.DeclaringType != typeof(Span<byte>)) throw new Exception($"Unexpected {called}.");
                if (called.Name == "get_Length") lengths++;
                else if (called.Name == "get_Item") indexers++;
                else throw new Exception($"Unexpected {called}.");
            }
            else if (op == OpCodes.Stind_I1) stores++;
            else if (op == OpCodes.Ret && stores > 0) returnsAfterStore++;
            else if (op == OpCodes.Newarr || op == OpCodes.Newobj || op == OpCodes.Box || op == OpCodes.Localloc ||
                op == OpCodes.Cpblk || op == OpCodes.Calli || op == OpCodes.Callvirt || op == OpCodes.Stsfld)
                throw new Exception($"Unexpected writer instruction {op}.");
        }
        if (compact && (widths != 1 || stores != 2))
            throw new Exception("Expected one width calculation and a compact group loop.");
        if (lengths != 1 || indexers != stores || stores == 0 || returnsAfterStore != 1)
            throw new Exception("Expected a single capacity gate and only success after publication.");
        return method;
    }

    private static void Reject(Action emit, string code = "GV3010")
    {
        try { emit(); }
        catch (InvalidDataException e) when (e.Message.StartsWith(code, StringComparison.Ordinal)) { return; }
        throw new Exception("Unexpected writer acceptance.");
    }
}
