// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // A record can keep its producing invocation alive until a much later
    // projection. Allocate cells for the paths actually entered. A page
    // stays in place while any request can be active in this invocation.
    // This includes expanding it while an evaluator holds a ref Slot.
    private readonly struct SlotStore
    {
        private const int Page = 8;
        private const int Retired = -1;
        private readonly Slot[]? direct;
        private readonly int[]? positions;
        private readonly Slot[]?[]? pages;

        internal SlotStore(int size, bool deferred)
        {
            // Short visits rarely touch the operations for all their fields.
            // Use flat storage up to two pages, or for a scalar result.
            if (!deferred || size <= 2 * Page) direct = new Slot[size];
            else
            {
                positions = new int[size];
                pages = new Slot[(size - 1 + Page - 1) / Page][];
            }
        }

        public ref Slot this[int id]
        {
            get
            {
                if (direct != null) return ref direct[id];
                // Activity ordinals start at one. Position zero holds
                // the number of assigned ordinals.
                if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
                ref int assigned = ref positions![id];
                if (assigned == Retired) throw new InvalidOperationException("Demand for a retired activity.");
                if (assigned == 0) assigned = ++positions[0];
                int index = assigned - 1;
                var page = pages![index / Page] ??= new Slot[Page];
                return ref page[index % Page];
            }
        }

        internal void ReleaseInput()
        {
            // KeepFields may already have dropped this cell while pruning
            // a skipped branch. The current projection can be skipped too.
            if (positions == null || positions[1] != Retired) this[1].Value = null;
        }

        internal bool Settled(int id)
        {
            if (direct != null) return direct[id].Phase == Phase.Done;
            int index = positions![id] - 1;
            return index >= 0 && pages![index / Page]![index % Page].Phase == Phase.Done;
        }

        // Once a visit has returned its locals, later demands can only
        // reach that invocation through those fields. Walk the verified
        // edges backwards. A settled scalar or fault needs no producer.
        // A returned record can still use any argument of its producer.
        internal void KeepFields(Invocation visit, DeferredRecord state)
        {
            if (positions == null || state.Owner != visit || visit.Body.Plan.Roots.Length != 1) return;
            var code = visit.Body.Code;
            Span<bool> keep = code.Length <= Plan.MaxActivities + 1 ? stackalloc bool[code.Length] : new bool[code.Length];
            keep.Clear();
            foreach (int root in state.Fields) keep[root] = true;
            for (int id = code.Length - 1; id > 0; id--)
            {
                if (!keep[id]) continue;
                var op = code[id];
                if (op == null || Settled(id) && this[id].Value is not DeferredRecord) continue;
                var a = op.Activity;
                foreach (int previous in op.Order) keep[previous] = true;
                bool skipped = false;
                foreach (int guard in a.Guards)
                {
                    int check = Math.Abs(guard);
                    keep[check] = true;
                    if (Settled(check) && this[check].Value is int test && (test != 0) != (guard > 0))
                    {
                        skipped = true;
                        break;
                    }
                }
                if (skipped) continue;
                foreach (int previous in a.After) keep[previous] = true;
                if (op.Kind == Kind.Select && Settled(a.Inputs[0]) && this[a.Inputs[0]].Value is int choice)
                {
                    keep[a.Inputs[0]] = true;
                    keep[a.Inputs[choice == 0 ? 2 : 1]] = true;
                }
                else foreach (int input in a.Inputs) keep[input] = true;
            }

            // The single root has returned. Suspended references identify
            // cells by (invocation, ordinal), never by physical page index.
            // Move surviving cells towards the first page in physical order.
            Span<int> owners = positions[0] <= Plan.MaxActivities ? stackalloc int[positions[0]] : new int[positions[0]];
            owners.Clear();
            for (int id = 1; id < positions.Length; id++)
            {
                if (positions[id] <= 0) continue;
                if (keep[id]) owners[positions[id] - 1] = id;
                else positions[id] = Retired;
            }
            int kept = 0;
            for (int i = 0; i < owners.Length; i++)
            {
                if (owners[i] == 0) continue;
                if (i != kept) pages![kept / Page]![kept % Page] = pages[i / Page]![i % Page];
                positions[owners[i]] = ++kept;
            }
            positions[0] = kept;
            if (kept % Page != 0) Array.Clear(pages![kept / Page]!, kept % Page, Page - kept % Page);
            for (int i = (kept + Page - 1) / Page; i < pages!.Length; i++) pages[i] = null;
        }

        internal void Clear()
        {
            if (direct != null) Array.Clear(direct);
            else
            {
                Array.Clear(positions!);
                foreach (var page in pages!)
                    if (page != null) Array.Clear(page);
            }
        }
    }
}
