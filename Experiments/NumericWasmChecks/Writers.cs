// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private delegate int Constant(Span<byte> destination, out int written);
    private delegate int Write<T>(T input, Span<byte> destination, out int written);
    private delegate int Borrow<T>(T input, ReadOnlySpan<byte> source, Span<byte> destination, out int written);

    private static void VerifyWriter(string name, ScalarPlan original, params object?[] samples)
    {
        var plan = Reopen(original);
        byte[] wasm = NumericWasm.EmitWriter(plan);
        if (!wasm.SequenceEqual(NumericWasm.EmitWriter(original))) throw new Exception($"Unstable {name} writer.");
        var run = Assembly.Load(Cil.EmitWriter(plan)).GetType("Give.Generated.Writer")!.GetMethod("Run")!;
        var input = plan.Input == null ? typeof(int) : run.GetParameters()[0].ParameterType;
        var payload = plan.InputLayout?.Fields.SingleOrDefault(f => f.Type == "bytes");
        var vectors = typeof(TypedChecks).GetMethod(nameof(WriterVectors), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(input).Invoke(null, [plan, run, payload, samples]);
        Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, source = payload?.Offset, vectors }));
    }

    private static List<object> WriterVectors<T>(ScalarPlan plan, MethodInfo run, RecordLayout.Field? payload,
        object?[] samples) where T : struct
    {
        var constant = plan.Input == null ? run.CreateDelegate<Constant>() : null;
        var write = plan.Input != null && payload == null ? run.CreateDelegate<Write<T>>() : null;
        var borrow = payload != null ? run.CreateDelegate<Borrow<T>>() : null;
        var vectors = new List<object>();
        foreach (var sample in samples)
        {
            var (fault, result) = Reference(plan, sample);
            var bytes = payload == null ? null : (byte[])((PublishedRecord)sample!).Fields[payload.Name];
            var input = sample == null ? default : (T)Typed(typeof(T), sample);
            var expected = (byte[]?)result;
            int size = expected?.Length ?? 4, length = bytes?.Length ?? 0;
            int start = Math.Max(32, size + 1);
            if (start + length > 2 * Monad.Runtime.Library.MaxUnits) start = size;
            var windows = new HashSet<(int From, int To, int Room)>
            {
                (start, 0, 0), (start, 0, Math.Max(0, size - 1)), (start, 0, size), (start, 0, size + 4)
            };
            if (size < 32 && length < 32)
            {
                windows.Add((8, 65535, size + 1));
                if (payload != null)
                {
                    // Both ends adjacent, overlapping in either direction,
                    // overlapping only the unused tail and short + overlap.
                    windows.Add((32, 32 - size, size + 4));
                    windows.Add((32, 33 - size, size));
                    windows.Add((32, 32, size));
                    windows.Add((32, 32, Math.Max(0, size - 1)));
                    windows.Add((32, 32 + length, size));
                    if (length > 0) windows.Add((32, 31 + length, size));
                }
            }
            var calls = new List<object>();
            foreach (var (from, to, room) in windows)
            {
                var memory = new byte[Math.Max(from + length, to + room) + 1];
                Array.Fill(memory, (byte)0xa5);
                bytes?.CopyTo(memory, from);
                var before = memory.ToArray();
                bool overlap = size > 0 && length > 0 && from < to + size && to < from + length;
                int status = fault != 0 ? fault : room < size ? 6 : overlap ? 7 : 0;
                if (status == 0) expected!.CopyTo(before, to);
                var destination = memory.AsSpan(to, room);
                int written;
                int actual = constant != null ? constant(destination, out written) :
                    write != null ? write(input, destination, out written) :
                    borrow!(input, memory.AsSpan(from, length), destination, out written);
                if (status != actual || written != (status == 0 ? size : 0) || !memory.SequenceEqual(before))
                    throw new Exception($"CIL writer expected status {status} at {from}/{to}/{room}, got {actual}.");
                calls.Add(new { from, to, room, status, written });
            }
            vectors.Add(new { input = Cells(plan.InputLayout, sample), bytes, expected, calls });
        }
        return vectors;
    }

    internal static void Writers()
    {
        WordWriters();
        VerifyWriter("constant", Compile("""
            public bytes main() { return Utf8("é"); }
            """), [null]);
        VerifyWriter("ordered", Compile("""
            public bytes main(int n) {
                var raw = ConcatBytes(Byte(n), Byte(100 / n));
                return if (n == -1) { Utf8("") } else { raw };
            }
            """), 2, 0, -1, -2, 255, 256, int.MinValue, int.MaxValue);
        VerifyWriter("metadata", Compile("""
            public record Part { int octet; bool enabled; }
            public record Frame { Part prefix; bytes data; int suffix; }
            public bytes main(Frame f) {
                var body = if (f.prefix.enabled) { f.data } else { Byte(7) };
                return Require(f.suffix >= 0, ConcatBytes(Byte(f.prefix.octet), ConcatBytes(body, Byte(f.suffix))));
            }
            """), (from enabled in new[] { true, false }
                   from suffix in new[] { -1, 0, 255, 256 }
                   select Record("Frame", ("prefix", Record("Part", ("octet", 255), ("enabled", enabled))),
                       ("data", new byte[] { 0, 128, 255 }), ("suffix", suffix))).Cast<object>().ToArray());

        static PublishedRecord Packet(int n, int length)
        {
            var bytes = new byte[length];
            new Random(length).NextBytes(bytes);
            return Record("Packet", ("data", bytes), ("tag", n));
        }
        int max = Monad.Runtime.Library.MaxUnits;
        VerifyWriter("repeat", Compile("""
            public record Packet { bytes data; int tag; }
            public bytes main(Packet p) {
                var twice = ConcatBytes(p.data, p.data);
                var body = if (p.tag == 0) { Byte(9) } else { twice };
                return if (p.tag == 3) { p.data } else { ConcatBytes(body, Byte(p.tag)) };
            }
            """), Packet(3, 0), Packet(7, 0), Packet(3, max), Packet(0, max + 1), Packet(0, 4),
            Packet(1, max / 2), Packet(256, max / 2), Packet(256, max / 2 + 1), Packet(7, 65536), Packet(7, 4));
        VerifyWriter("loop", Compile("""
            public record Item { int value; bytes payload; }
            public bytes main(Item m) {
                var data = Utf8("é");
                var left = m.value;
                for (var i = 0; i < 4; i++) {
                    data = ConcatBytes(data, Byte(48 + left % 10));
                    left = left / 10;
                    if (left == 0) { break; }
                }
                return ConcatBytes(data, m.payload);
            }
            """), new[] { 0, 9, 10, 123, 7000, 12345 }.Select(n =>
                Record("Item", ("value", n), ("payload", new byte[] { 0, 127, 255 }))).Cast<object>().ToArray());

        Refuse(() => NumericWasm.EmitWriter(Compile("public int main(int n){return n;}")));
        Refuse(() => NumericWasm.EmitWriter(Compile("public bytes main(bytes b){return b;}")));
        Refuse(() => NumericWasm.EmitWriter(Compile("""
            public record Pair { bytes a; bytes b; }
            public bytes main(Pair p) { return ConcatBytes(p.a, p.b); }
            """)));
        string repeated = "public bytes main(int n) { var x0 = Byte(n);";
        for (int i = 1; i <= 8; i++) repeated += $"var x{i} = ConcatBytes(x{i-1}, x{i-1});";
        Refuse(() => NumericWasm.EmitWriter(Compile(repeated + "return ConcatBytes(x8,x0);}")), "GV3011");
    }
}
