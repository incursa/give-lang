// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class NumericWasm
{
    /// <summary>Emit run with the plan's depth-first i64 input cells and an
    /// i32 status followed by one i64 per output leaf. A sole bytes input
    /// takes an i64 offset and length in the exported memory. A failed call
    /// returns zero in every result cell.</summary>
    public static byte[] EmitRecord(ScalarPlan plan)
    {
        var decoder = VarIntLowering.Reader(plan);
        if (decoder == null) NumericTarget.Validate(plan, record: true);
        var output = plan.OutputLayout!;
        if (output.Leaves.Any(t => t is not ("bool" or "bit" or "char") && !Integral.Integer(t)))
            throw new InvalidDataException("GV3010: Wasm record results need fixed-width leaves.");

        // Each descriptor is verified on its own. A shared nominal type
        // must also have one meaning across the two ends of the call.
        if (plan.InputLayout != null)
        {
            var inputs = RecordLayout.Ports(plan.Input!).ToDictionary(p => p.Layout.Name, p => p.Layout.Descriptor);
            foreach (var (_, layout, _) in RecordLayout.Ports(plan.Output))
                if (inputs.TryGetValue(layout.Name, out string? prior) && prior != layout.Descriptor)
                    throw new InvalidDataException($"GV3010: Conflicting Wasm record layouts for {layout.Name}.");
        }
        var writer = new Writer
        {
            ResultCells = output.Leaves.Length,
            Source = plan.Input == "bytes" ? 0 : -1
        };
        return decoder == null ? writer.Build(plan, null) : writer.Build(decoder);
    }

    private sealed partial class Writer
    {
        internal int ResultCells { get; init; } = 1;

        // Only the complete, verified unsigned base-128 loop can reach
        // this path. Each word has a distinct local until final publication.
        internal byte[] Build(VarIntLowering.Decoder decoder)
        {
            const int length = 0, position = 1, shift = 2, octet = 3, first = 4;
            int next = first;
            Start(1, first + ResultCells - 1);
            Get(length); Literal(Monad.Runtime.Library.MaxUnits); If(Op.Gt); Exit(5); End();

            void Read(int error)
            {
                Get(position); Get(length); If(Op.Gte); Exit(error); End();
                Get(position); Emit(Op.ReadSpanByte); Set(octet);
                Get(position); Literal(1); Emit(Op.Add); Set(position);
            }

            if (decoder.Tag) { Read(3); Get(octet); Set(next++); }
            foreach (bool narrow in decoder.Narrow)
            {
                int value = next++;
                Literal(0); Set(shift);
                Emit(Op.Loop);
                Read(4);
                // Reject excess high bits and a continuation at the final
                // group. No shift can reach or exceed the word width.
                Get(shift); Literal(narrow ? 28 : 63); If(Op.Eq);
                Get(octet); Literal(narrow ? 15 : 1); If(Op.Gt); Exit(4); End();
                End();
                Get(value); Get(octet); Literal(127); Emit(Op.And);
                Get(shift); Emit(Op.Shl); Emit(Op.Or); Set(value);
                // Zero is canonical only as the sole group.
                Get(shift); If(Op.Truth);
                Get(octet); If(Op.Eqz); Exit(4); End();
                End();
                Get(shift); Literal(7); Emit(Op.Add); Set(shift);
                Get(octet); Literal(128); Emit(Op.Gte); Emit(Op.Repeat);
            }
            PublishRecord([.. Enumerable.Range(first, next - first), position]);
            End();
            return Module(2, MaxBufferPages);
        }

        protected override void PublishRecord(int[] fields)
        {
            if (fields.Length != ResultCells || fields.Any(i => i < 0))
                throw new InvalidDataException("GV3010: Expected one live Wasm cell per record leaf.");
            body.AddRange([0x41, 0]);
            foreach (int field in fields) Get(field);
            body.Add(0x0f);
        }
    }
}
