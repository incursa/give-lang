// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class RecordCilChecks
{
    internal static void Run()
    {
        // The pinned module was built from the repository's LF source bytes.
        static SourceText FileSource(string name) =>
            new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "periods", name)).ReplaceLineEndings("\n"), name);

        byte[] time = GiveModule.Create("Incursa.Time", [FileSource("Instants.gv"), FileSource("Periods.gv")]).Write();
        var module = GiveModule.Read(time, "704b19c4f8ab23ae25c839fa4b5ca59ca8a8345679780215f5be07182d340548");
        ScalarPlan Link(string file) => module.Link(SyntaxTree.ParseGiveText(FileSource(file))).Plan().Scalar!;

        LoopResults();
        ColumnResults();
        NestedColumns();
        ExtendedLayouts();
        SpanRecordChecks.Check();
        var move = Link("Move.gv");
        Reject(() => Cil.EmitNumeric(move));
        var change = new Kernel(move);
        const long max = 3155378975999999999;
        long[] ticks = [long.MinValue, -1, 0, 1, 2, 4, 5, 8, max - 1, max, max + 1, long.MaxValue];
        foreach (long a in ticks)
        foreach (long b in ticks)
        foreach (long c in ticks)
        {
            var request = Record("Request", ("start", a), ("end", b), ("newStart", c));
            change.Check(request);
        }

        var period = new Kernel(Link("Window.gv"));
        foreach (long tick in ticks) period.Check(tick);

        var mixed = new Kernel(Compile("""
            public record SampleInput { bool enabled; long delta; uint count; ulong total; ulong divisor; }
            public record Summary { bool active; long delta; uint count; ulong ratio; ulong repeated; long next; }
            public Summary main(SampleInput s) {
                var ratio = if (s.enabled) { s.total / s.divisor } else { s.total };
                return Summary(s.enabled, s.delta, s.count, ratio, ratio, s.delta + 1);
            }
            """));
        // Both fields read the same conditional quotient. Count decoded
        // operations, not matching bytes in operands or branch offsets.
        var ops = FixedEditCilChecks.Decode(mixed.Run.GetMethodBody()!.GetILAsByteArray()!).ToArray();
        if (ops.Count(op => op == OpCodes.Div_Un) != 1 || ops.Count(op => op == OpCodes.Stobj) != 1 ||
            ops.Contains(OpCodes.Call) || ops.Contains(OpCodes.Callvirt))
            throw new Exception("Expected one inline quotient and one publication.");

        foreach (bool enabled in new[] { false, true })
        foreach (long delta in new[] { long.MinValue, -1, long.MaxValue, 5L })
        foreach (ulong divisor in new[] { 0UL, 1UL, 3UL, 1UL << 63 })
            mixed.Check(Record("SampleInput", ("enabled", enabled), ("delta", delta),
                ("count", uint.MaxValue), ("total", ulong.MaxValue), ("divisor", divisor)));

        var words = new Kernel(Compile("""
            public record Words { sbyte a; byte b; short c; ushort d; int e; }
            public record ResultWords { Words data; bool negative; }
            public ResultWords main(ResultWords input) {
                return ResultWords(input.data, input.data.e < 0);
            }
            """));
        words.Check(Record("ResultWords", ("data", Record("Words", ("a", sbyte.MinValue),
            ("b", byte.MaxValue), ("c", short.MinValue), ("d", ushort.MaxValue), ("e", int.MinValue))),
            ("negative", false)));
        new Kernel(Compile("public record Pair { int x; int y; } public Pair main(){return Pair(7,9);}")).Check(null);
        var guarded = new Kernel(Compile("""
            public record CheckedPair { int first; int second; }
            public CheckedPair main(int n) requires(n > 0) { return CheckedPair(n, 42 / n); }
            """));
        foreach (int n in new[] { 2, 0, -1, 3 }) guarded.Check(n);
        Reject(() => Cil.EmitRecord(Compile("public int main(int n){return n;}")));
        Reject(() => Cil.EmitRecord(Compile("public record Label { text name; } public Label main(text n){return Label(n);}")));
    }

    private static PublishedRecord Record(string name, params (string Name, object Value)[] fields) =>
        new(name, fields.ToDictionary(pair => pair.Name, pair => pair.Value));

    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText("namespace Probe;" + source, "Probe.gv")));
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static void Reject(Action emit)
    {
        try { emit(); }
        catch (InvalidDataException e) when (e.Message.StartsWith("GV3010:", StringComparison.Ordinal)) { return; }
        throw new Exception("Unexpected target acceptance.");
    }

    // Each image has its own nominal types. Only the test uses reflection.
    internal sealed class Kernel
    {
        private readonly ScalarPlan plan;
        private readonly Type result;
        private object? previous;
        public MethodInfo Run { get; }

        public Kernel(ScalarPlan original)
        {
            plan = ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(original.Write()));
            byte[] image = Cil.EmitRecord(plan);
            if (!image.SequenceEqual(Cil.EmitRecord(original))) throw new Exception("Non-repeatable record CIL.");
            var assembly = Assembly.Load(image);
            if (assembly.GetReferencedAssemblies().Any(a => a.Name != "System.Runtime"))
                throw new Exception("Unexpected deployment dependency.");
            Run = assembly.GetType("Give.Generated.Records")!.GetMethod("Run")!;
            var output = Run.GetParameters()[^1];
            result = output.ParameterType.GetElementType()!;
            if (!output.IsOut || !result.IsValueType || result.Name != plan.OutputLayout!.Name)
                throw new Exception("Expected the declared record as one out value.");
        }

        public void Check(object? input, int? expectedStatus = null, PublishedRecord? expectedValue = null)
        {
            int status = 0;
            object? expected;
            PublishedRecord? value = null;
            try { value = (PublishedRecord)ScalarRunner.RunChecked(plan, input); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
            {
                status = 1 + (int)failure;
            }
            expected = value == null ? Activator.CreateInstance(result) : Typed(result, value);
            if (expectedStatus.HasValue && status != expectedStatus ||
                expectedValue != null && !Equals(expected, Typed(result, expectedValue)))
                throw new Exception($"{result.Name}: checked execution disagrees with the reference answer.");
            // Reuse the previous value so an early exit that failed to
            // overwrite an old success, or wrote a prefix, is observable.
            object?[] args = input == null ? [previous] : [Typed(Run.GetParameters()[0].ParameterType, input), previous];
            var actual = (int)Run.Invoke(null, args)!;
            previous = args[^1];
            if (actual != status || !Equals(previous, expected))
                throw new Exception($"{result.Name}: expected status {status} and complete value, got {actual}.");
        }

        internal static object Typed(Type type, object value)
        {
            if (value is not PublishedRecord record)
                return type == value.GetType() ? value : throw new Exception($"Wrong CLR width for {value}.");
            var fields = type.GetFields();
            if (type.Name != record.Type || !type.IsValueType || !fields.All(f => f.IsInitOnly) ||
                !fields.Select(f => f.Name).SequenceEqual(record.Fields.Keys))
                throw new Exception($"Invalid CLR shape for {record.Type}.");
            var args = fields.Select(f => Typed(f.FieldType, record.Fields[f.Name])).ToArray();
            var boxed = Activator.CreateInstance(type, args)!;
            if (fields.Where((f, i) => !Equals(f.GetValue(boxed), args[i])).Any())
                throw new Exception($"Invalid constructor for {record.Type}.");
            return boxed;
        }
    }
}
