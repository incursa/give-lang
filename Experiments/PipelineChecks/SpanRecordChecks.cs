// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class SpanRecordChecks
{
    private delegate int Run<T>(ReadOnlySpan<byte> bytes, out T result) where T : struct;

    internal static void Check()
    {
        var sensor = Compile(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sensor.gv")));
        Reject(() => Cil.EmitNumeric(sensor));
        byte[][] samples = [
            [2, 7, 0], [0x85, 0x34, 0xfe, 0xf0, 7], [], [1], [1, 2], [0x80, 0xff, 0xff],
            [0xff, 0xff, 0xff, 0xff], [0, 0, 0], [127, 0, 128], [128, 0, 128, 0]
        ];
        Verify(sensor, samples, expectedReads: 4);

        // A direct read fails with InvalidValue. A one-byte slice (brackets)
        // or invalid parent slice fails with Bounds even with backing bytes.
        byte[][] windows = [[], [0], [0, 255], [1, 0], [0, 99, 88], [1, 99, 88], [1, 2, 3, 4, 5]];
        foreach (string expression in new[] {
            "ByteAt(data, ByteCount(data)-1)", "ByteAt(data, -1)", "data[-1]",
            "ByteAt(data, 2147483647)", "data[2147483647]",
            "ByteCount(Slice(data, ByteCount(data), 0))",
            "ByteCount(Slice(data, 1, -1))", "ByteCount(Slice(data, 2147483647, 2))",
            "ByteAt(Slice(Slice(data, 1, 3), 1, 2), 1)",
            "ByteAt(if (data[0] == 0) { Slice(data, 1, 1) } else { Slice(data, 1, 2) }, 1)",
            "if (ByteCount(data) == 0) { 9 } else { data[0] }",
            "Require(ByteCount(data) > 1, ByteAt(data, 1))"
        }) Verify(Probe(expression), windows);
        var limit = Monad.Runtime.Library.MaxUnits;
        byte[] full = new byte[limit];
        full[^1] = 255;
        Verify(Probe("ByteAt(data, ByteCount(data)-1)"), [full, new byte[limit + 1], [42]]);
        Verify(Compile("namespace Test; public record Fixed { int code; } public Fixed main(bytes ignored){return Fixed(7);}"),
            [[], full, new byte[limit + 1], [1]], expectedReads: 0);
        Verify(Compile("namespace Test; public record Word { ulong high; uint unsigned; }" +
            "public Word main(bytes b) { return Word((ulong)b[0] << 56, (uint)b[1] << 24); }"),
            [[255, 128], [128], [128, 255]]);
        Reject(() => Cil.EmitRecord(Probe("ByteCount(Retain(Slice(data, 0, 1)))")));
        Reject(() => Cil.EmitRecord(Compile("namespace Test; public record Blob { bytes data; } public Blob main(bytes b){return Blob(b);}")));
        Reject(() => Cil.EmitRecord(Compile("namespace Test; public record Blob { bytes data; } public record Size { int n; }" +
            " public Size main(Blob b){return Size(ByteCount(b.data));}")));
        Loops();
        BorrowedRows();
    }

    private static void BorrowedRows()
    {
        var plan = Compile("""
            namespace Frames;
            private record Message { bytes body; }
            public record Parsed { int size; int total; }
            public Parsed main(bytes data) {
                var frames = Append(Message[](),Message(data));
                var body = frames[0].body;
                var total = 0;
                foreach (var b in Slice(body,1,ByteCount(body)-1)) { total += b; }
                return Parsed(ByteCount(body),total);
            }
            """);
        Verify(plan, [[], [1], [2, 13, 29], [3, 0, 1, 255], [0, 255],
            new byte[Monad.Runtime.Library.MaxUnits], [1, 1]], expectedReads: 1);

        // One projection can resolve to either a literal or the supplied
        // span. A length of two selects a missing row. The next call must
        // still read the caller's current window, including its offset.
        var packets = OwnedColumn.Append("bytes", OwnedColumn.Empty("bytes"), new byte[] { 12, 13 });
        var mixed = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(packets) },
            new(3, Form.Apply, "ColumnAppend.bytes", "bytes", [2,1], [], []),
            new(4, Form.Apply, "ByteCount", "int", [1], [], []),
            new(5, Form.Apply, "ColumnGet.bytes", "bytes", [3,4], [], []),
            new(6, Form.Apply, "ByteCount", "int", [5], [], []),
            new(7, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(8, Form.Apply, "ByteAt", "int", [5,7], [], []),
            new(9, Form.Apply, "PublishRecord", "record.Packet.count.int.first.int", [6,8], [], [])
        ], 9));
        Verify(mixed, [[], [234], [17, 18], [0], [], [255]], expectedReads: 2, tableReads: 1);

        // A caller's span can be a bytes item, but cannot supply an
        // unverified encoded column, even through a dormant projection.
        Reject(() => Cil.EmitRecord(new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0),
            new(2, Form.Constant, "Bytes", "bytes", [], [], [])
                { Bytes = new(OwnedColumn.Empty("bytes")) },
            new(3, Form.Apply, "ColumnAppend.bytes", "bytes", [2,1], [], []),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(5, Form.Apply, "ColumnGet.bytes", "bytes", [3,4], [], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [5], [], []),
            new(7, Form.Apply, "PublishRecord", "record.Result.count.int", [4], [], [])
        ], 7))));
    }

    private static void Loops()
    {
        byte[][] cases = [[], [0], [1], [3, 4, 5], [8, 0, 9], [255, 128, 127, 0], [.. Enumerable.Range(0, 256).Select(i => (byte)i)]];
        // The same sum through a captured index and a byte iterator. Both
        // declarations share a single traversal across the published fields.
        foreach (var loop in new[] {
            "for (var i = 0; i < ByteCount(data); i++) { sum += data[i]; }",
            "for (var i = 0; i < ByteCount(data); i++) { sum += ByteAt(data,i); }",
            "foreach (int item in data) { sum += item; }"
        })
            Verify(Compile($$"""
                namespace Packet;
                public record Totals { int size; int sum; }
                public record Header { Totals values; int repeated; }
                public Header main(bytes data) {
                    var sum = 0;
                    {{loop}}
                    return Header(Totals(ByteCount(data),sum),sum);
                }
                """), cases, expectedReads: 1, expectedFailures: 2);

        // The two failure sites above are the input length and the checked
        // addition. A different index, extent, start or view still needs its
        // own check, with the appropriate bracket or explicit-read status.
        foreach (string loop in new[] {
            "for (var i = 0; i < ByteCount(data); i++) { sum += data[i+1]; }",
            "for (var i = 0; i < ByteCount(data)+1; i++) { sum += ByteAt(data,i); }",
            "for (var i = -1; i < ByteCount(data); i++) { sum += data[i]; }",
            "for (var i = 0; i < ByteCount(data); i++) { sum += ByteAt(Slice(data,1,ByteCount(data)-1),i); }",
            "for (var i = 0; i < ByteCount(data); i++) { sum += Require(i > 0, data[i]); }"
        })
            Verify(Compile($$"""
                namespace Packet;
                public record Tally { int total; }
                public Tally main(bytes data) {
                    var sum = 0;
                    {{loop}}
                    return Tally(sum);
                }
                """), cases, expectedReads: 1);

        Verify(Compile("""
            namespace Frame;
            public record Scan { int visits; int total; }
            public Scan main(bytes data) {
                var count = 0;
                var total = 0;
                foreach (int item in Slice(data, 1, ByteCount(data)-1)) {
                    if (item == 0) { break; }
                    total += 120 / item;
                    count += 1;
                }
                return Scan(count,total);
            }
            """), cases, expectedReads: 1);

        Verify(Compile("""
            namespace Frame;
            public record Scan { int size; int total; }
            public Scan main(bytes data) {
                var total = 0;
                foreach (int item in data) { total += Require(item != 255, 42 / item); }
                return Scan(ByteCount(data),total);
            }
            """), cases, expectedReads: 1);
        Reject(() => Cil.EmitRecord(Compile("""
            namespace Frame;
            public record Scan { int size; }
            public Scan main(bytes data) {
                var block = data;
                for (var i = 0; i < 3; i++) { block = ConcatBytes(block, Byte(i)); }
                return Scan(ByteCount(block));
            }
            """)));
    }

    private static ScalarPlan Probe(string expression) => Compile(
        "namespace Test; public record Pair { int length; int selected; }" +
        "public Pair main(bytes data) { return Pair(ByteCount(data), " + expression + "); }");

    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Sensor.gv")));
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static void Reject(Action emit)
    {
        try { emit(); }
        catch (InvalidDataException e) when (e.Message.StartsWith("GV3010:", StringComparison.Ordinal)) { return; }
        throw new Exception("Unexpected byte input or result acceptance.");
    }

    internal static void Verify(ScalarPlan plan, byte[][] samples, int? expectedReads = null, int tableReads = 0,
        int? expectedFailures = null)
    {
        var expected = samples.Select(bytes =>
        {
            try { return (0, (PublishedRecord?)ScalarRunner.RunChecked(plan, bytes)); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
            { return (1 + (int)failure, null); }
        }).ToArray();
        byte[] image = Cil.EmitRecord(plan);
        if (!image.SequenceEqual(Cil.EmitRecord(ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(plan.Write())))))
            throw new Exception("Byte input deployment changed on reload.");
        var assembly = Assembly.Load(image);
        var run = assembly.GetType("Give.Generated.Records")!.GetMethod("Run")!;
        var parameters = run.GetParameters();
        var result = parameters[1].ParameterType.GetElementType()!;
        if (parameters[0].ParameterType != typeof(ReadOnlySpan<byte>) || !parameters[1].IsOut ||
            !result.IsValueType || result.Name != plan.OutputLayout!.Name)
            throw new Exception("Wrong span signature.");
        int reads = Inspect(run, tableReads);
        if (expectedFailures.HasValue)
        {
            int failures = FixedEditCilChecks.Decode(run.GetMethodBody()!.GetILAsByteArray()!)
                .Count(op => op == OpCodes.Initobj);
            if (failures != expectedFailures)
                throw new Exception($"Expected {expectedFailures} failure sites in CIL, got {failures}.");
        }
        if (expectedReads.HasValue && reads != expectedReads)
            throw new Exception($"Expected {expectedReads} byte reads in CIL, got {reads}.");
        // A span cannot be boxed. Close the delegate over the actual result
        // struct once, then call the generated method directly on each slice.
        typeof(SpanRecordChecks).GetMethod(nameof(Compare), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(result).Invoke(null, [run, samples, expected]);
    }

    private static void Compare<T>(MethodInfo method, byte[][] samples, (int, PublishedRecord?)[] expected) where T : struct
    {
        var run = method.CreateDelegate<Run<T>>();
        T value = default;
        for (int i = 0; i < samples.Length; i++)
        {
            byte[] owner = [0xa5, .. samples[i], 0x5a];
            var (status, record) = expected[i];
            int code = run(owner.AsSpan(1, samples[i].Length), out value);
            if (code != status || !value.Equals(record == null ? default(T) : RecordCilChecks.Kernel.Typed(typeof(T), record)))
                throw new Exception($"Case {i} expected status {status} and complete value, got {code}.");
            if (owner[0] != 0xa5 || owner[^1] != 0x5a || !owner.AsSpan(1, samples[i].Length).SequenceEqual(samples[i]))
                throw new Exception("Input modified.");
        }
    }

    private static int Inspect(MethodInfo method, int tableReads)
    {
        var body = method.GetMethodBody()!;
        var il = body.GetILAsByteArray()!;
        var storage = method.DeclaringType!.Assembly.GetTypes().SelectMany(t => t.GetFields(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)).ToArray();
        if (storage.Length != tableReads || storage.Any(f => !f.IsPrivate || !f.IsInitOnly ||
            !f.Attributes.HasFlag(FieldAttributes.HasFieldRVA)) ||
            body.LocalVariables.Any(v => v.LocalType != typeof(long) && v.LocalType != typeof(int)))
            throw new Exception("Unexpected storage in span kernel.");
        int lengths = 0, indexers = 0, reads = 0;
        foreach (var (op, offset) in FixedEditCilChecks.Instructions(il))
        {
            if (op == OpCodes.Call || op == OpCodes.Newobj)
            {
                var called = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset))!;
                if (op == OpCodes.Newobj && called.DeclaringType!.IsValueType &&
                    called.Module == method.Module) continue;
                if (called.DeclaringType != typeof(ReadOnlySpan<byte>)) throw new Exception($"Unexpected {called}.");
                if (called.Name == "get_Length") lengths++;
                else if (called.Name == "get_Item") indexers++;
                else throw new Exception($"Unexpected {called}.");
            }
            else if (op == OpCodes.Ldind_U1) reads++;
            else if (op == OpCodes.Box || op == OpCodes.Newarr || op == OpCodes.Cpblk || op == OpCodes.Localloc ||
                op == OpCodes.Callvirt || op == OpCodes.Calli || op == OpCodes.Stfld || op == OpCodes.Stsfld)
                throw new Exception($"Unexpected {op} in span kernel.");
        }
        if (lengths != 1 || indexers + tableReads != reads) throw new Exception("Expected one length and direct byte reads.");
        // The only generated callees construct numeric value types. Their
        // bodies must also be free of calls, boxing and buffer creation.
        foreach (var type in method.Module.GetTypes().Where(t => t.IsValueType))
        foreach (var ctor in type.GetConstructors())
        foreach (var op in FixedEditCilChecks.Decode(ctor.GetMethodBody()!.GetILAsByteArray()!))
            if (op != OpCodes.Ldarg_0 && op != OpCodes.Ldarg_1 && op != OpCodes.Ldarg_2 &&
                op != OpCodes.Ldarg_3 && op != OpCodes.Ldarg_S && op != OpCodes.Ldarg &&
                op != OpCodes.Stfld && op != OpCodes.Ret)
                throw new Exception($"Unexpected {op} in {type.Name} constructor.");
        return reads;
    }
}
