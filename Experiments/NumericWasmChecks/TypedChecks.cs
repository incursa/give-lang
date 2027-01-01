// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText("namespace Test;" + source, "Test.gv")));
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static ScalarPlan Reopen(ScalarPlan plan) => ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));

    private static void Refuse(Action emit, string code = "GV3010")
    {
        try { emit(); }
        catch (InvalidDataException e) when (e.Message.StartsWith(code, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected {code} before emission.");
    }

    private static PublishedRecord Record(string name, params (string Name, object Value)[] fields) =>
        new(name, fields.ToDictionary(f => f.Name, f => f.Value));

    private static object Typed(Type type, object value)
    {
        if (value is not PublishedRecord record) return value;
        if (record.Type != type.Name) throw new Exception($"Unexpected nominal type {type}.");
        return Activator.CreateInstance(type, type.GetFields().Select(field =>
            Typed(field.FieldType, record.Fields[field.Name])).ToArray())!;
    }

    private static (int Status, object? Result) Reference(ScalarPlan plan, object? input)
    {
        try { return (0, ScalarRunner.RunChecked(plan, input)); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { return (1 + (int)failure, null); }
    }

    // Decimal strings keep all 64 bits across JSON, including the high
    // bit of unsigned values carried through signed WebAssembly cells.
    private static IEnumerable<string> Cells(RecordLayout? layout, object? value)
    {
        if (value == null) yield break;
        if (layout == null)
        {
            long n = value switch
            {
                byte[] bytes => bytes.Length,
                bool flag => flag ? 1 : 0,
                _ => unchecked((long)Integral.Number(value))
            };
            yield return n.ToString(CultureInfo.InvariantCulture);
            yield break;
        }
        var record = (PublishedRecord)value;
        if (record.Type != layout.Name) throw new Exception("Wrong checked record identity.");
        foreach (var field in layout.Fields)
            foreach (string cell in Cells(field.Child, record.Fields[field.Name])) yield return cell;
    }

    private delegate int Read<T>(ReadOnlySpan<byte> bytes, out T result);

    private static (int, object) ReadSpan<T>(MethodInfo method, byte[] input) where T : struct
    {
        byte[] owner = [0xa5, .. input, 0x5a];
        int status = method.CreateDelegate<Read<T>>()(owner.AsSpan(1, input.Length), out T result);
        if (owner[0] != 0xa5 || owner[^1] != 0x5a || !owner.AsSpan(1, input.Length).SequenceEqual(input))
            throw new Exception("CIL changed the borrowed input.");
        return (status, result);
    }

    private static void VerifyRecord(string name, ScalarPlan original, params object?[] samples)
    {
        var plan = Reopen(original);
        byte[] wasm = NumericWasm.EmitRecord(plan);
        if (!wasm.SequenceEqual(NumericWasm.EmitRecord(original))) throw new Exception($"Unstable {name} image.");
        var run = Assembly.Load(Cil.EmitRecord(plan)).GetType("Give.Generated.Records")!.GetMethod("Run")!;
        var output = run.GetParameters()[^1].ParameterType.GetElementType()!;
        var span = typeof(TypedChecks).GetMethod(nameof(ReadSpan), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(output);
        var vectors = new List<object>();
        object? previous = null;
        foreach (object? sample in samples)
        {
            var (status, expected) = Reference(plan, sample);
            int actual;
            if (sample is byte[] data)
                (actual, previous) = ((int, object))span.Invoke(null, [run, data])!;
            else
            {
                object?[] args = sample == null ? [previous] : [Typed(run.GetParameters()[0].ParameterType, sample), previous];
                actual = (int)run.Invoke(null, args)!;
                previous = args[^1];
            }
            if (actual != status || !Equals(previous, expected == null ? Activator.CreateInstance(output) : Typed(output, expected)))
                throw new Exception($"{name} expected status {status} and all fields, got {actual} from CIL.");
            vectors.Add(new
            {
                input = sample is byte[] ? [] : Cells(plan.InputLayout, sample).ToArray(),
                bytes = sample as byte[], status,
                result = expected == null ? Enumerable.Repeat("0", plan.OutputLayout!.Leaves.Length) : Cells(plan.OutputLayout, expected)
            });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, vectors }));
    }
}
