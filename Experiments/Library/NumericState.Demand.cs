// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        // Demand a nested loop outside a deferred field only when the
        // current projection proves it must run. An overwritten field may
        // contain a very expensive loop, or a failure that must stay hidden.
        private readonly Dictionary<int, int> seedProducer = [];

        // A missing projection means only the tuple is required. A present
        // projection with no index means every alternative selects an actual
        // field, but the index depends on the chosen arm.
        private readonly record struct Projection(int? Index);
        private readonly record struct Arm(bool Total, int Producer = 0, int? Index = null);

        // After evaluating the condition, both arms may start by asking for
        // fields of one loop. Emit the producer once at that exact point.
        // Nested selectors may only be crossed when their tests cannot fail,
        // consume visits, or demand a guarded or ordered dependency.
        private readonly List<Arm> arms = [default];

        private void ShareProducer(Activity select, Path path)
        {
            if (!plan.UsesIteration || deferredStatus.HasValue) return;
            var limit = Math.Max(select.Inputs[1], select.Inputs[2]);
            while (arms.Count <= limit)
            {
                var a = At(arms.Count);
                arms.Add(Describe(a));
            }
            var common = Alternatives(select);
            if (common.Producer != 0)
                Demand(common.Producer, path, new Projection(common.Index));

            // Specialized activities follow their inputs, including captures.
            // Reject nonlocal control and anything outside the total subset.
            Arm Describe(Activity a)
            {
                if (!Plain(a)) return default;
                if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
                {
                    int owner = a.Inputs[0];
                    var producer = At(owner);
                    return Plain(producer) && Iteration.StepName(producer.Name) != null && NumericState(producer.Type)
                        ? new(false, owner, Index(a)) : default;
                }
                if (a.Form == Form.Select)
                    return arms[a.Inputs[0]].Total ? Alternatives(a) : default;
                if (a.Form is Form.Constant or Form.Argument) return new(true);
                if (a.Name is "Flag" or "Truth" or "Nonzero" or "Not" or "Copy" or "Widen" or
                    "Same" or "Different" or "Greater" or "AtLeast" or "Less" or "AtMost")
                {
                    foreach (int input in a.Inputs)
                        if (!arms[input].Total) return default;
                    return new(true);
                }
                return default;
            }

            Arm Alternatives(Activity a)
            {
                var yes = arms[a.Inputs[1]];
                var no = arms[a.Inputs[2]];
                if (yes.Total && no.Total) return new(true);
                return yes.Producer != 0 && yes.Producer == no.Producer
                    ? new(false, yes.Producer, yes.Index == no.Index ? yes.Index : null) : default;
            }
        }

        private static bool Plain(Activity a) => a.Guards.IsEmpty && a.After.IsEmpty;

        private bool PlainUpdate(LoopSite site, out Activity update)
        {
            var terminal = At(site.Last);
            update = At(terminal.Inputs[1]);
            var stop = At(terminal.Inputs[0]);
            return terminal.Name == "BlockResult" && Plain(terminal) &&
                   update.Name == "BlockState" && Plain(update) &&
                   stop.Name == "Truth" && Plain(stop) &&
                   At(stop.Inputs[0]) is { Name: "Const", Literal: 0 } no && Plain(no);
        }

        // Follow the first operand only. The test of a conditional is always
        // needed. A scalar counted loop with a plain literal bound always
        // requests its seed first, even on zero visits. Stop at any guard,
        // serial edge, unknown operation or possibly failing header.
        private int FirstPrior(LoopSite site, int id)
        {
            while (id >= site.First)
            {
                var a = At(id);
                if (!Plain(a)) break;
                if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
                    return a.Inputs[0] == site.Map[1] ? Index(a) : -1;
                if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal) && !NumericState(a.Type) &&
                    At(a.Inputs[0]) is { Name: "Const" } count && Plain(count))
                    id = a.Inputs[1];
                else if (a.Name is "Copy" or "Widen" or "Narrow" or "CastChecked" or "Flag" or
                    "Truth" or "Nonzero" or "Not" or "Select" or "Less" or "Greater" or
                    "Same" or "Different" or "AtLeast" or "AtMost" or "Add" or "Sub" or "Mul" or
                    "Div" or "Mod" or "BitAnd" or "BitOr" or "BitXor" or "Shl" or "Shr" or "Ushr")
                    id = words.TryGetValue(id, out var word) ? word.Left : a.Inputs[0];
                else break;
            }
            return -1;
        }

        // Every live field starts by requesting a previous field. Following
        // that chain through any number of visits therefore reaches the seed.
        // If every seed field comes from the same producer, run just that
        // producer here. Its individual field failures remain deferred.
        private void PrepareSeed(Activity call, LoopSite site, State state, int seed, Path path)
        {
            if (!Plain(call) || At(seed) is not { Name: "BlockState" } tuple || !Plain(tuple) ||
                !PlainUpdate(site, out var update)) return;
            int common = 0;
            foreach (var field in state.Fields)
            {
                var read = At(tuple.Inputs[field.Index]);
                if (!read.Name.StartsWith("BlockField.", StringComparison.Ordinal) || !Plain(read)) return;
                int owner = read.Inputs[0];
                if (common != 0 && common != owner || !NumericState(At(owner).Type) || !Plain(At(owner)) ||
                    Iteration.StepName(At(owner).Name) == null ||
                    !state.ByIndex.ContainsKey(FirstPrior(site, update.Inputs[field.Index]))) return;
                common = owner;
            }
            if (common == 0) return;
            Demand(common, path);
            seedProducer[call.Id] = common;
        }

        // The first real read names one field. When its update starts with
        // the same field of the previous visit, the whole recurrence must
        // run in increasing index order. Stop tests and serial obligations
        // that could change this order keep the ordinary deferred path.
        private void DemandRecurrence(LoopSite site, int? projection, Path visit)
        {
            if (projection is not int index || !PlainUpdate(site, out var update)) return;
            int id = update.Inputs[index];
            if (FirstPrior(site, id) != index) return;
            for (int i = site.First; i < site.Last; i++)
                if (Iteration.StepName(At(i).Name) != null)
                {
                    Demand(id, visit);
                    return;
                }
        }
    }
}
