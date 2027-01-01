// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class NumericWasm
{
    /// <summary>Collect fixed frames or length-prefixed packets from one
    /// stable byte window. The destination receives little-endian pairs of
    /// signed 64-bit ordinals and values. Return status and bytes written.</summary>
    public static byte[] EmitSegments(SegmentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new Writer { Source = 0, Writes = true }.Build(plan);
    }

    private sealed partial class Writer
    {
        internal byte[] Build(SegmentPlan plan)
        {
            const int length = 0, position = 1, ordinal = 2, payload = 3, count = 4;
            const int index = 5, sample = 6, value = 7, written = 8, first = 9;
            const int pairBytes = 2 * sizeof(long);
            bool packets = plan.Framing == SegmentPlan.PacketContract;
            int largest = plan.Stages.Select(s => s.Body.Item.Steps.Length)
                .Append(plan.Predicate?.Item.Steps.Length ?? 0).Max();
            Start(1, first + 2 * largest);
            Get(length); Literal(MaxBytes); Fail(Op.Gt, 5);
            if (plan.Take == 0)
            {
                Exit(0);
                End();
                return Module(4, MaxBufferPages);
            }

            // A packet always consumes a header, even with an empty payload.
            // Size private storage from the maximum possible output count.
            int maxRows = MaxBytes / (packets ? sizeof(uint) : plan.Width);
            int outputBytes = pairBytes * Math.Min(maxRows, plan.Take ?? maxRows);
            Get(length); If(Op.Truth);
            Emit(Op.Loop);
            if (packets)
            {
                Get(length); Get(position); Emit(Op.Sub); Literal(sizeof(uint)); Fail(Op.Lt, 5);
                LoadLocal(Source); Get(position); Emit(Op.Add);
                body.AddRange([0xa7, 0x35, 0, 0]); // i64.load32_u
                Set(payload);
                Get(payload); Literal(plan.Width); Fail(Op.Gt, 5);
                Get(position); Literal(sizeof(uint)); Emit(Op.Add); Set(position);
            }
            else { Literal(plan.Width); Set(payload); }
            Get(length); Get(position); Emit(Op.Sub); Get(payload); Fail(Op.Lt, 5);
            if (plan.Slice is { } slice)
            {
                Get(payload); Literal(slice.Offset + slice.Length); Fail(Op.Lt, 5);
                Literal(slice.Length);
            }
            else Get(payload);
            Set(count);
            if (plan.Reduction == "lengths") { Get(count); Set(value); }
            else
            {
                Literal(0); Set(value);
                Loop(index, count, () =>
                {
                    Get(position); Get(index); Emit(Op.Add);
                    if (plan.Slice is { Offset: > 0 } selected) { Literal(selected.Offset); Emit(Op.Add); }
                    Emit(Op.ReadSpanByte);
                    if (plan.Predicate is { } predicate)
                    {
                        Set(sample);
                        MapItem(predicate, sample, first, plan.CheckedPredicate);
                        Emit(Op.Eqz); Emit(Op.Eqz);
                    }
                    // Even a full byte window sums to less than Int32.MaxValue.
                    Get(value); Emit(Op.Add); Set(value);
                });
            }

            int filters = 0;
            foreach (var stage in plan.Stages)
            {
                MapItem(stage.Body, value, first, stage.Checked);
                if (stage.Kind == "filter") { If(Op.Truth); filters++; }
                else Set(value);
            }
            Get(written); body.Add(0xa7); Get(ordinal); PrivateMemory(0x37, 0);
            Get(written); body.Add(0xa7); Get(value); PrivateMemory(0x37, sizeof(long));
            Get(written); Literal(pairBytes); Emit(Op.Add); Set(written);
            while (filters-- > 0) End();

            // Filtered frames still consume ordinals. Stop on the last
            // accepted frame before even looking for the next header.
            Get(position); Get(payload); Emit(Op.Add); Set(position);
            Get(ordinal); Literal(1); Emit(Op.Add); Set(ordinal);
            Get(position); Get(length); Emit(Op.Lt);
            if (plan.Take is int take)
            {
                Get(written); Literal((long)take * pairBytes); Emit(Op.Lt); Emit(Op.And);
            }
            Emit(Op.Repeat);
            End();
            CheckDestination(written);
            PublishPrivate(0, written);
            Exit(0, written);
            End();
            int pages = (outputBytes + 65535) / 65536;
            return Module(4, Math.Max(MaxBufferPages, MaxBytes / 65536 + pages), pages);
        }
    }
}
