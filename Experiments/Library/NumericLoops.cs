// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        // A slot in the schedule identifies one producer in one lexical
        // invocation. Only the first two arguments are visit-local. Captures
        // are references into the enclosing scope and keep its readiness.
        private sealed record LoopSite(string Step, int First, int Last, int[] Map);
        private readonly Dictionary<int, LoopSite> loops = [];
        private readonly HashSet<int> visitChecks = [];
        private readonly Dictionary<int, int> spanBounds = [];

        // A specialized index belongs to just one step invocation. Bind its
        // extent to the exact span or view demanded by the loop header. The
        // same binding is valid in a nested step capturing that index.
        private void BindSpanBound(Activity call, LoopSite site)
        {
            if (!SpanInput || plan.HasByteConstants) return;
            bool range = Iteration.IsRange(call.Name);
            if (range ? ColumnSource(call.Inputs[0], At) is not { Name: "Const", Literal: >= 0 }
                : !call.Name.StartsWith("Iterate.", StringComparison.Ordinal)) return;
            var bound = ColumnSource(call.Inputs[range ? 2 : 0], At);
            if (bound.Name == "ByteCount")
                spanBounds.Add(site.Map[2], ColumnSource(bound.Inputs[0], At).Id);
        }

        // All operands, including the immediate parent slice, have already
        // been demanded. Brackets lower to a one-byte slice and a read at
        // zero. Other slices must still check their complete requested range.
        private bool TrySpanAccess(Activity a, int dst, int origin, int index)
        {
            if (!SpanInput || plan.HasByteConstants) return false;
            var source = ColumnSource(a.Inputs[0], At);
            var offset = ColumnSource(a.Inputs[1], At);
            if (a.Name == "Slice" && ColumnSource(a.Inputs[2], At) is not { Name: "Const", Literal: 1 })
                return false;
            bool inLoop = spanBounds.TryGetValue(offset.Id, out int id) && source.Id == id;
            bool inSlice = source.Name == "Slice" && offset is { Name: "Const", Literal: 0 } &&
                ColumnSource(source.Inputs[2], At) is { Name: "Const", Literal: > 0 };
            if (!inLoop && !inSlice) return false;
            Get(origin); Get(index); Emit(Op.Add);
            if (a.Name == "ByteAt") Emit(Op.ReadSpanByte);
            Set(dst);
            return true;
        }

        private LoopSite BindStep(Activity call, string step)
        {
            if (loops.TryGetValue(call.Id, out var bound)) return bound;
            var body = plan.Functions[step];
            int first = activities.Count + 1;
            int[] map = new int[body.Steps.Length + 1];
            foreach (var row in body.Steps)
            {
                var source = row.Activity;
                if (source.Form == Form.Argument && source.Id > 2)
                {
                    map[source.Id] = call.Inputs[source.Id - 1];
                    continue;
                }
                if (activities.Count >= ExpansionLimit)
                    throw new InvalidDataException($"GV3011: numeric step specialization exceeds {ExpansionLimit} slots at {step}.");
                int id = map[source.Id] = activities.Count + 1;
                activities.Add(source with
                {
                    Id = id,
                    Inputs = [.. source.Inputs.Select(i => map[i])],
                    After = [.. source.After.Select(i => map[i])],
                    Guards = [.. source.Guards.Select(i => i < 0 ? -map[-i] : map[i])]
                });
                if (NumericState(source.Type) && Iteration.StepName(source.Name) != null)
                    nestedState.Add(id, (body, source.Id));
                slots.Add(source.Id == 1 ? slots[call.Id] : Value(id));
                direct.Add(source.Form == Form.Argument);
            }
            FindWords(body, map);
            var site = new LoopSite(step, first, activities.Count, map);
            BindSpanBound(call, site);
            loops.Add(call.Id, site);
            return site;
        }

        private void Iterate(Activity call, string step, Path path, Projection? projection)
        {
            if (deferredStatus != null)
                throw new InvalidDataException("GV3010: a deferred state field would start an additional loop.");
            int source = call.Inputs[0], seed = call.Inputs[1];
            // Demand the header from left to right before the seed, even if empty.
            bool range = Iteration.IsRange(call.Name);
            Demand(source, path);
            if (range) Demand(call.Inputs[2], path);
            Demand(seed, path);
            if (call.Inputs.Length == 3 &&
                PopCountLowering.TryMask(call, At(source), At(seed), At(call.Inputs[2]), plan.Functions[step], out ulong mask))
            {
                int word = call.Inputs[2];
                Demand(word, path);
                Get(slots[word]);
                if (mask != ulong.MaxValue) { Literal(unchecked((long)mask)); Emit(Op.And); }
                Emit(Op.PopCount64);
                // Contributions are nonnegative. Only a positive final
                // overflow is possible, and no later visit can hide it.
                bool addSeed = At(seed) is not { Name: "Const", Literal: 0 };
                if (addSeed) { Get(slots[seed]); Emit(Op.Add); }
                Set(slots[call.Id]);
                if (addSeed) FitsInt(slots[call.Id], 1);
                return;
            }
            var site = BindStep(call, step);
            int count = slots[range ? call.Inputs[2] : source], state = slots[call.Id], index = slots[site.Map[2]];
            bool bytes = call.Name.StartsWith("IterateBytes.", StringComparison.Ordinal);
            if (bytes)
            {
                // The state parameter aliases the loop result, and the
                // terminal tuple is not stored. Use those two free locals for
                // the selected extent and cursor. Capture slots stay intact.
                count = Value(site.First);
                index = Value(site.Last);
                TableOperation(call, count, slots[source], -1, At(source), "ByteCount");
            }
            var fields = BindState(call, site);
            if (fields == null) { Get(slots[seed]); Set(state); }
            else
            {
                if (projection.HasValue) PrepareSeed(call, site, fields, seed, path);
                Stage(fields, seed, path, initial: true);
            }
            // Compare the signed endpoints directly. The last visited index
            // is strictly below the end, so even its increment always fits.
            void Start() { if (range) Get(slots[source]); else Literal(0); }
            Get(count); Start(); Emit(Op.Gt); If();
            Start(); Set(index);
            Emit(Op.Loop);
            // Clear only flags actually read by this visit. The compacting
            // pass removes unused clears just as it removes unused remembers.
            code.Add(new(Op.Clear, call.Id));
            if (bytes && SpanInput && !plan.HasByteConstants)
            {
                // Every selected view is relative to this span. Its range
                // was checked at demand and the loop enforces index < count.
                // No second branch on the view or per-byte Give check.
                Get(slots[source]); Get(index); Emit(Op.Add); Emit(Op.ReadSpanByte);
                Set(slots[site.Map[2]]);
            }
            else if (bytes)
                TableOperation(call, slots[site.Map[2]], slots[source], index, At(source), "ByteAt");
            var visit = path.Fork();
            visit.RepeatedThrough = site.First - 1;
            var terminal = At(site.Last);
            foreach (int edge in terminal.After) Demand(edge, visit);
            int stop = terminal.Inputs[0], next = terminal.Inputs[1];
            Demand(stop, visit);
            Demand(next, visit);
            // Stop can itself be the previous Boolean state. Load before
            // replacing it. A stopping visit still commits the next value.
            if (fields != null)
            {
                DemandRecurrence(site, projection?.Index, visit);
                Stage(fields, next, visit, initial: false);
            }
            Get(slots[stop]); Emit(Op.Eqz);
            if (fields == null) { Get(slots[next]); Set(state); }
            else foreach (var field in fields.Fields) Transfer(field.Staged, field.Current);
            Get(index); Literal(1); Emit(Op.Add); Set(index);
            Get(index); Get(count); Emit(Op.Lt); Emit(Op.And);
            Emit(Op.Repeat);
            End();
            // A plain positive literal guarantees at least one visit. Only
            // keep outer producers demanded on every successful branch.
            if (!range && !bytes && At(source) is { Name: "Const", Literal: > 0 } bound && Plain(bound))
                foreach (int id in visit.Ready)
                    if (id < site.First && NumericState(At(id).Type) && Plain(At(id))) path.Ready.Add(id);
            // For other bounds the loop may never have run. Keep possible
            // completions in parent scope, never child facts or guards.
            foreach (int id in visit.Possible)
                if (id < site.First) path.Possible.Add(id);
        }
    }
}
