// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class PayloadWriterChecks
{
    private delegate int Write<T>(T input, ReadOnlySpan<byte> data, Span<byte> destination, out int written);
    private delegate int Kernel<T>(T metadata, ReadOnlySpan<byte> data, Span<byte> destination, out int written);

    internal static void Run()
    {
        var message = Compile(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Telemetry.gv")));
        var write = Emit(message);
        string[] files = ["BitOperations.gv", "VarInt.gv", "Frames.gv", "CompactMessage.gv"];
        var sources = files.Select(name => new SourceText(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "binary", name)), name)).ToArray();
        const string route = "Samples.EncodeMessage", frame = "Give.Binary.WriteVarFrame";
        var entries = new GivePackage([.. sources], entries: [route, frame]).Model.Link([route, frame], []);
        var encode = new EntryRunner(entries[route], (_, _) => throw new Exception("Unexpected host"));
        var wrap = new EntryRunner(entries[frame], (_, _) => throw new Exception("Unexpected host"));
        CompactWriter(sources, encode);
        WriterLoops();
        foreach (int length in new[] { 0, 1, 2, 127, 128, 255, 256, 257, 16383, 16384, 65535, 65536 })
        {
            var data = Data(length);
            byte[] reference = Message(127, data);
            if (!reference.SequenceEqual((byte[])encode.RunChecked([127UL, data])) ||
                !reference.AsSpan(1).SequenceEqual((byte[])wrap.RunChecked([data, 65536])))
                throw new Exception($"BCL disagreement at {length}");
            Check(message, write, 127, data, 0, reference);
        }
        Check(message, write, 5, Data(65537), 4);
        Check(message, write, -1, Data(9), 4);
        Check(message, write, 128, Data(0), 4);
        Aliasing(write);

        // Payload first, then metadata. The repeated child must itself
        // succeed before a later byte can fault or the result can be sized.
        var packet = Compile("""
            namespace Test;
            public record Packet { bytes data; int tag; }
            public bytes main(Packet p) {
                var twice = ConcatBytes(p.data, p.data);
                var body = if (p.tag == 0) { Byte(9) } else { twice };
                return if (p.tag == 3) { p.data } else { ConcatBytes(body, Byte(p.tag)) };
            }
            """);
        var repeat = Emit(packet);
        int max = Monad.Runtime.Library.MaxUnits;
        byte[] full = Data(max), half = Data(max / 2);
        Check(packet, repeat, 3, [], 0, []);
        Check(packet, repeat, 3, full, 0, full);
        Check(packet, repeat, 0, full, 0, [9, 0]);
        Check(packet, repeat, 0, Data(max + 1), 5);
        // The overlap rule also covers a branch that omits the payload.
        var shared = Data(10);
        var original = shared.ToArray();
        if (repeat(0, shared, shared.AsSpan(1), out int written) != 7 || written != 0 ||
            !shared.SequenceEqual(original)) throw new Exception("Ignored payload overlap.");
        Check(packet, repeat, 1, half, 5);
        Check(packet, repeat, 256, Data(1), 1);
        Check(packet, repeat, 256, half, 1);
        Check(packet, repeat, 256, Data(half.Length + 1), 5);
        Check(packet, repeat, -1, Data(65536), 1);
        Check(packet, repeat, 7, [], 0, [7]);
        byte[] big = Data(65536);
        Check(packet, repeat, 7, big, 0, [.. big, .. big, 7]);

        Reject("public record R { bytes x; bytes y; } public bytes main(R r){return ConcatBytes(r.x,r.y);}");
        Reject("public record R { bytes x; int y; } public bytes main(R r){return Retain(Slice(r.x,0,r.y));}");
        string program = "public record R { int n; bytes p; } public bytes main(R r){var a0=Byte(r.n);";
        for (int i = 1; i <= 8; i++) program += $"var a{i}=ConcatBytes(a{i-1},a{i-1});";
        Reject(program + "return ConcatBytes(ConcatBytes(a8,a0),r.p);}", "GV3011");

        // No generated header bytes here. A small graph must still not
        // expand to an unbounded number of independent copy instructions.
        program = "public record R { int n; bytes p; } public bytes main(R r){var a0=r.p;";
        for (int i = 1; i <= 12; i++) program += $"var a{i}=ConcatBytes(a{i-1},a{i-1});";
        Reject(program + "return a12;}", "GV3011");
    }

    private static byte[] Message(byte channel, byte[] data)
    {
        List<byte> result = [channel];
        int n = data.Length;
        do
        {
            int digit = n % 128;
            n /= 128;
            result.Add((byte)(digit + (n == 0 ? 0 : 128)));
        } while (n != 0);
        result.AddRange(data);
        return result.ToArray();
    }

    private static byte[] Data(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }

    private static void Aliasing(Kernel<int> run)
    {
        // Payload at [8,12). Selected output is six bytes. Cover both
        // adjacency directions, unused tail, and partial or full overlaps.
        foreach (var (start, size, channel, status) in new (int, int, int, int)[] {
            (3, 6, 1, 7), (8, 6, 1, 7), (11, 6, 1, 7), (8, 1, 1, 6), (8, 1, -1, 4),
            (12, 6, 1, 0), (2, 6, 1, 0), (2, 16, 1, 0) })
        {
            var storage = Data(20);
            var expected = storage.ToArray();
            if (status == 0) Message(1, storage[8..12]).CopyTo(expected, start);
            int code = run(channel, storage.AsSpan(8, 4), storage.AsSpan(start, size), out int written);
            if (code != status || written != (status == 0 ? 6 : 0) || !storage.SequenceEqual(expected))
                throw new Exception($"Overlap at {start}, capacity {size}: got {code}, expected {status}.");
        }
    }

    private static void Check<T>(ScalarPlan plan, Kernel<T> run, T metadata, byte[] data, int error, byte[]? expected = null)
        where T : struct
    {
        var layout = plan.InputLayout!;
        var fields = layout.Fields.ToDictionary(f => f.Name, f => f.Type == "bytes" ? (object)data : metadata);
        byte[]? result = null;
        int failure = 0;
        try { result = (byte[])ScalarRunner.RunChecked(plan, new PublishedRecord(layout.Name, fields)); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { failure = (int)kind + 1; }
        if (error != failure || (expected == null ? result != null : result == null || !result.SequenceEqual(expected)))
            throw new Exception($"Checked result {failure} disagrees at {metadata}, {data.Length}.");

        byte[] owner = [0xff, .. data, 0x80];
        int count = expected?.Length ?? 10;
        foreach (int capacity in new[] { 0, Math.Max(0, count - 1), count, count + 4 })
        {
            var destination = new byte[capacity + 5];
            Array.Fill(destination, (byte)0xa7);
            var want = destination.ToArray();
            int status = error != 0 ? error : capacity < count ? 6 : 0;
            if (status == 0) expected!.CopyTo(want, 2);
            int code = run(metadata, owner.AsSpan(1, data.Length), destination.AsSpan(2, capacity), out int written);
            if (code != status || written != (status == 0 ? count : 0) || !destination.SequenceEqual(want) ||
                owner[0] != 0xff || owner[^1] != 0x80 || !owner.AsSpan(1, data.Length).SequenceEqual(data))
                throw new Exception($"Writer {metadata}, {data.Length}, capacity {capacity}: got {code}, expected {status}.");
        }
    }

    private static ScalarPlan Compile(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Telemetry.gv")));
        return analysis.Scalar ?? throw new Exception(string.Join(", ", analysis.Diagnostics));
    }

    private static void Reject(string body, string code = "GV3010")
    {
        var plan = Compile("namespace Test;" + body);
        try { Cil.EmitWriter(plan); }
        catch (InvalidDataException e) when (e.Message.StartsWith(code, StringComparison.Ordinal)) { return; }
        throw new Exception("Unexpected input or output acceptance.");
    }

    private static Kernel<int> Emit(ScalarPlan plan) => Emit<int>(plan);

    private static Kernel<T> Emit<T>(ScalarPlan plan, int? maxStores = null, int expectedWidths = 0) where T : struct
    {
        byte[] image = Cil.EmitWriter(plan);
        if (!image.SequenceEqual(Cil.EmitWriter(ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(plan.Write())))))
            throw new Exception("Payload writer changed on reload.");
        var method = Assembly.Load(image).GetType("Give.Generated.Writer")!.GetMethod("Run")!;
        var input = method.GetParameters()[0].ParameterType;
        if (input.GetFields() is not [{ FieldType: var type }] || type != typeof(T))
            throw new Exception("Expected just one metadata field.");
        int copies = 0, overlaps = 0, stores = 0, widths = 0;
        var body = method.GetMethodBody()!;
        if (body.LocalVariables.Any(v => v.LocalType != typeof(long) && v.LocalType != typeof(int) &&
                v.LocalType != typeof(byte))) throw new Exception("Unexpected payload storage.");
        var il = body.GetILAsByteArray()!;
        foreach (var (op, offset) in FixedEditCilChecks.Instructions(il))
        {
            if (op == OpCodes.Stind_I1) stores++;
            if (op == OpCodes.Call)
            {
                var callee = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset))!;
                if (expectedWidths != 0 && callee.Equals(typeof(System.Numerics.BitOperations).GetMethod(
                    "LeadingZeroCount", [typeof(ulong)]))) widths++;
                else if (callee.DeclaringType == typeof(ReadOnlySpan<byte>) && callee.Name == "CopyTo") copies++;
                else if (callee.DeclaringType == typeof(MemoryExtensions) && callee.Name == "Overlaps") overlaps++;
                else if (callee.DeclaringType != typeof(Span<byte>) && callee.DeclaringType != typeof(ReadOnlySpan<byte>) ||
                    callee.Name is not ("Slice" or "get_Item" or "get_Length" or "op_Implicit"))
                    throw new Exception($"Unexpected writer call {callee}.");
            }
            if (op == OpCodes.Newarr || op == OpCodes.Newobj || op == OpCodes.Box || op == OpCodes.Localloc ||
                op == OpCodes.Callvirt || op == OpCodes.Calli || op == OpCodes.Stsfld)
                throw new Exception($"Unexpected payload instruction {op}.");
        }
        if (widths != expectedWidths) throw new Exception($"Expected {expectedWidths} width calculations, got {widths}.");
        if (copies == 0 || overlaps != 1) throw new Exception("Expected bulk transfer and overlap guard.");
        if (maxStores is int limit && (copies != 1 || stores > limit))
            throw new Exception($"Repeated a payload or generated prefix. Found {copies} copies and {stores} stores.");
        return (Kernel<T>)typeof(PayloadWriterChecks).GetMethod(nameof(Bind), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(input, typeof(T)).Invoke(null, [method])!;
    }

    private static Kernel<T> Bind<TInput, T>(MethodInfo method) where T : struct
    {
        var run = method.CreateDelegate<Write<TInput>>();
        return (T metadata, ReadOnlySpan<byte> bytes, Span<byte> output, out int written) =>
            run((TInput)Activator.CreateInstance(typeof(TInput), metadata)!, bytes, output, out written);
    }
}
