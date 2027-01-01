// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // Historical Fold has a per-source bound, independent of ordinary
    // iteration policy. Validate before either scheduler requests the seed.
    private static int FoldCount(object source, out byte[]? bytes)
    {
        bytes = ScalarRunner.Materialize(source) as byte[];
        int count = bytes?.Length ?? (int)source;
        if (count is < 0 or > ScalarPlan.MaxIterations)
            throw new ArgumentOutOfRangeException(nameof(count), "Fold requires 0..65536 steps.");
        return count;
    }

    // A deferred record points back to its invocation. Carry only its settled
    // leaves across visits so the chain cannot retain all previous frames.
    private sealed class FoldRecord(object?[] fields)
    {
        public readonly object?[] Fields = fields;
    }

    private sealed class FoldWork(int count, byte[]? bytes, Demand seed)
    {
        public readonly int Count = count;
        public readonly byte[]? Bytes = bytes;
        public Demand Current = seed;
        public int Next;
        public int Field;
        public FoldRecord? Pending;
        public FoldRecord? First;
        public FoldRecord? Second;
        public bool NextIsSecond;
        // A strict fold has one active step. Once its scalar state (or every
        // direct scalar field) has settled, its memo cells cannot be observed
        // by a later visit. Reuse the invocation, but clear every cell first.
        public Invocation? Step;
    }

    // Only one unconditional final product may borrow the prior carrier. No
    // earlier record, child call, observation or extra root can retain it.
    private static bool CanReuseFoldCarrier(Plan plan)
    {
        static bool Scalar(string type) => type is "bool" or "int" or "long" or "text" or "bytes" or "lines" ||
            Integral.Extended(type);
        if (plan.Roots is not [var root] || root != plan.Result || root != plan.Steps.Length ||
            plan.Steps.Length < 3 ||
            plan.Steps[0].Activity is not { Form: Form.Argument } first ||
            !first.Type.StartsWith("record.", StringComparison.Ordinal) ||
            plan.Steps[1].Activity is not { Form: Form.Argument, Type: "int" } ||
            plan.Steps[root - 1] is not { Activity: { Form: Form.Apply, Name: "Record" } result,
                Previous: null } terminal ||
            !terminal.Predecessors.IsDefaultOrEmpty || !result.Guards.IsEmpty || !result.After.IsEmpty ||
            result.Effect != Effect.Pure || result.Resource != null || !result.Groups.IsDefault ||
            result.Type != first.Type || result.Inputs.Any(id => !Scalar(plan.Steps[id - 1].Activity.Type)))
            return false;
        foreach (var step in plan.Steps.Skip(2).Take(plan.Steps.Length - 3))
        {
            var a = step.Activity;
            if (a.Form == Form.Argument || a.Effect != Effect.Pure || !Scalar(a.Type) ||
                a.Name.StartsWith("call.", StringComparison.Ordinal) ||
                a.Name.StartsWith("host.", StringComparison.Ordinal) ||
                a.Name.StartsWith("scalar.", StringComparison.Ordinal) ||
                a.Name.StartsWith("Column", StringComparison.Ordinal) ||
                a.Name.StartsWith("Block", StringComparison.Ordinal) ||
                a.Name == "RecordReady" ||
                a.Name.StartsWith("Iterate", StringComparison.Ordinal) ||
                a.Name.StartsWith("Fold", StringComparison.Ordinal) ||
                EntryRegistry.IsObservation(a.Name)) return false;
        }
        return true;
    }

    private static Demand? AdvanceFold(Demand work, Instruction op, Calls? calls, ApplicationLog? recording)
    {
        var body = op.Callee!;
        ref var slot = ref work.State;
        var fold = (FoldWork)slot.Value!;
        ref var current = ref fold.Current.State;
        if (current.Phase != Phase.Done) return fold.Current;
        slot.Value = null;
        if ((slot.Fault = current.Fault) != null) return null;
        object? state = current.Value;
        if (state is DeferredRecord product)
        {
            if (fold.Pending == null)
            {
                // The current step may still read its prior FoldRecord while
                // these fields settle. Only write the other private buffer.
                var target = fold.NextIsSecond ? fold.Second : fold.First;
                if (target == null)
                {
                    target = new FoldRecord(new object?[product.Fields.Length]);
                    if (fold.NextIsSecond) fold.Second = target;
                    else fold.First = target;
                }
                else Array.Clear(target.Fields);
                fold.Pending = target;
            }
            while (fold.Field < product.Fields.Length)
            {
                var field = product.Owner.At(product.Fields[fold.Field]);
                if (field.State.Phase != Phase.Done)
                {
                    slot.Value = fold;
                    return field;
                }
                if ((slot.Fault = field.State.Fault) != null) return null;
                fold.Pending.Fields[fold.Field++] = field.State.Value;
            }
            state = fold.Pending;
            fold.Pending = null;
            fold.NextIsSecond = !fold.NextIsSecond;
            fold.Field = 0;
        }
        if (fold.Next == fold.Count)
        {
            slot.Value = state;
            return null;
        }

        calls?.Admit();
        int i = fold.Next++;
        // Owned arguments, fresh memo slots, no caller-specific proof facts.
        var step = fold.Step;
        if (step == null) fold.Step = step = new Invocation(body, null, windowed: work.Owner.Windowed);
        else
        {
            // All leaves of this exact result are settled in the other
            // buffer. Keep only its immutable owner and field references.
            // Start the Record instruction again so recording stays exact.
            var carrier = op.Reuse ? current.Value as DeferredRecord : null;
            step.Slots.Clear();
            if (carrier != null) step.Slots[body.Plan.Result].Value = carrier;
        }
        step.Slots[1] = new() { Phase = Phase.Done, Value = state };
        step.Slots[2] = new() { Phase = Phase.Done, Value = fold.Bytes == null ? i : fold.Bytes[i] };
        slot.Value = fold;
        fold.Current = step.At(body.Plan.Result);
        recording?.Admit(step, work.Owner, ScalarPlan.FoldName(op.Activity.Name)!, op.Activity.Id, i);
        return fold.Current;
    }
}
