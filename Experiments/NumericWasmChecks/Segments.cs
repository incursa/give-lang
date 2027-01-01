// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class TypedChecks
{
    // Supply the reference engines with borrowed slices and the first
    // demanded framing error. Never inspect a suffix after the visitor stops.
    private static SegmentSource Frames(string contract, byte[] input) => new(contract, (width, visit, token) =>
    {
        int position = 0;
        long ordinal = 0;
        while (position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            int length = width;
            if (contract == SegmentPlan.PacketContract)
            {
                if (input.Length - position < sizeof(uint)) throw new InvalidDataException("Incomplete header.");
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(position));
                if (size > width) throw new InvalidDataException("Packet exceeds the declared width.");
                position += sizeof(uint);
                length = (int)size;
            }
            if (length > input.Length - position) throw new InvalidDataException("Incomplete payload.");
            if (!visit(input.AsSpan(position, length), ordinal++)) return;
            position += length;
        }
    });

    private static byte[] Pairs(long[][] result)
    {
        byte[] bytes = new byte[16 * result.Length];
        for (int i = 0; i < result.Length; i++)
        {
            if (result[i].Length != 2) throw new Exception("Expected an ordinal and value.");
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 16), result[i][0]);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 16 + 8), result[i][1]);
        }
        return bytes;
    }

    internal static void SegmentModels()
    {
        byte[][] frames = [[], [1], [0, 0], [0, 1, 2], [1, 3, 5, 6], [255, 255, 1, 0],
            [0, 0, 1, 0, 2, 3, 4, 5], [31, 1, 32, 0, 2, 0], [1, 0, 0, 0, 1], [0, 0, 1, 1, 3], []];
        byte[][] packets = [[], [0], [1, 0, 0], [0, 0, 0, 0], [255, 255, 255, 255],
            [4, 0, 0, 0, 1, 2, 3, 4], [3, 0, 0, 0, 1, 2], [1, 0, 0, 0, 3],
            [3, 0, 0, 0, 9, 1, 2, 3, 0, 0, 0, 9, 3, 4], [3, 0, 0, 0, 9, 1, 2, 3, 0, 0, 0, 9, 3, 4, 1],
            [0, 0, 0, 0, 1, 0, 0, 0, 62], [2, 0, 0, 0, 1, 3, 1, 0, 0, 0, 32], []];
        void Check(string name, SegmentPlan original)
        {
            var plan = SegmentPlan.Read(Encoding.UTF8.GetBytes(original.Write()));
            byte[] wasm = NumericWasm.EmitSegments(plan);
            if (!wasm.SequenceEqual(NumericWasm.EmitSegments(original))) throw new Exception($"Unstable {name} image.");
            var run = Assembly.Load(Cil.EmitSegments(plan)).GetType("Monad.Generated.SegmentPipeline")!
                .GetMethod("Run")!.CreateDelegate<Func<SegmentSource, CancellationToken, long[][]>>();
            bool packet = plan.Framing == SegmentPlan.PacketContract;
            var vectors = new List<object>();
            foreach (byte[] input in packet ? packets : frames)
            {
                var source = Frames(plan.Framing, input);
                vectors.Add(CollectionVector(name, input, () => Pairs(SegmentRunner.Run(plan, source)),
                    () => Pairs(run(source, default))));
            }
            Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, supportsCil = true, vectors }));
        }

        Check("fixed", new(2, null, [], null));
        Check("fixed-slice", new(SegmentPlan.Contract, 2, new(1, 1), "sumBytes", null, false, [], null));
        Check("skip", new(2, null, [new("filter", Binary("Less", 0, true)),
            new("map", Binary("Sub", 10)), new("filter", Binary("Less", 0))], 2));
        Check("prefix", new(2, null, [new("filter", Binary("Less", 0, true))], 1));
        Check("division", new(2, null, [new("map", Binary("Div", 71, true))], null));
        Check("filtered", new(2, null, [new("filter", Binary("Less", 0, true)),
            new("map", Binary("Mod", 71, true), true)], null));
        Check("packets", new(SegmentPlan.PacketContract, 3, null, "lengths", null, false, [], null));
        Check("take-two", new(SegmentPlan.PacketContract, 3, null, "lengths", null, false, [], 2));
        Check("no-demand", new(SegmentPlan.PacketContract, 3, null, "sumBytes", null, false, [], 0));
        Check("packet-slice", new(SegmentPlan.PacketContract, 3, new(1, 2), "sumBytes", null, false, [], null));
        Check("zero-slice", new(SegmentPlan.PacketContract, 3, new(1, 0), "lengths", null, false, [], null));
        foreach (bool check in new[] { false, true })
        {
            Check($"counts-{check}", new(SegmentPlan.PacketContract, 3, null, "countWhere", Binary("Add", int.MaxValue),
                check, [], 1));
            Check($"rotate-{check}", new(SegmentPlan.PacketContract, 3, null, "countWhere", Binary("RotateLeft", 1, true),
                check, [], null));
            Check($"overflow-{check}", new(2, null, [new("map", Binary("Mul", int.MaxValue), check)], null));
            Check($"minimum-{check}", new(2, null, [new("map", Binary("Mul", 0)),
                new("map", Binary("Add", int.MinValue)), new("map", Binary("Div", -1), check)], null));
        }
    }
}
