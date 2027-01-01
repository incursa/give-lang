// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // One structured instruction stream for both targets. Resolve local
    // numbers only after all control-flow joins have been visited.
    private sealed partial class Schedule
    {
        private readonly record struct Instruction(Op Code, long Value = 0, int Result = -1);
        private readonly List<Instruction> code = [];
        private int[]? recordSlots;

        private void Get(int slot)
        {
            if (constants.TryGetValue(slot, out long n)) Literal(n);
            else code.Add(new(Op.Load, slot));
        }
        private void Set(int slot) => code.Add(new(Op.Store, slot));
        private void Literal(long n) => code.Add(new(Op.Constant, n));
        private void Emit(Op op) => code.Add(new(op));
        private void If() => code.Add(new(Op.If));
        private void Else() => code.Add(new(Op.Else));
        private void End() => code.Add(new(Op.End));
        private void Exit(int error, int result = -1)
        {
            if (deferredStatus is not int status)
            {
                code.Add(new(Op.Return, error, result));
                return;
            }
            if (error is < 1 or > 5 || result >= 0)
                throw new InvalidDataException("GV3010: only Give value failures can be deferred.");
            Literal(error);
            Set(status);
            Emit(Op.AbortField);
        }
        private void Remember(int slot) => code.Add(new(Op.Remember, slot));

        internal object? Write(NumericTarget? target)
        {
            int size = stateSlots == 0 ? inputs.Length + slots.Count * 2 : StateBase + stateSlots;
            int[] reads = new int[size], writes = new int[size];
            foreach (var op in code)
            {
                if (op.Code == Op.Load) reads[op.Value]++;
                if (op.Code == Op.Store) writes[op.Value]++;
                if (op.Result >= 0) reads[op.Result]++;
            }
            // All leaves stay live until the single, final publication.
            if (recordSlots != null)
                foreach (int slot in recordSlots) reads[slot]++;
            var compact = new List<Instruction>(code.Count);
            foreach (var op in code)
            {
                if (op.Code == Op.Clear)
                {
                    var site = loops[(int)op.Value];
                    for (int id = site.First; id <= site.Last; id++)
                        if (reads[Flag(id)] != 0)
                        {
                            compact.Add(new(Op.Constant, 0));
                            compact.Add(new(Op.Store, Flag(id)));
                        }
                    continue;
                }
                if (op.Code == Op.Remember)
                {
                    if (reads[op.Value] == 0) continue;
                    compact.Add(new(Op.Constant, 1));
                    compact.Add(new(Op.Store, op.Value));
                    continue;
                }
                // The next read is the sole use. Keep the value on the
                // stack only when no instruction or block boundary intervenes.
                if (op.Code == Op.Load && reads[op.Value] == 1 && writes[op.Value] == 1 &&
                    compact.Count > 0 && compact[^1] == new Instruction(Op.Store, op.Value))
                {
                    compact.RemoveAt(compact.Count - 1);
                    continue;
                }
                if (op.Code == Op.If)
                {
                    compact.Add(new(Op.If, (long)Condition(compact)));
                    continue;
                }
                compact.Add(op);
            }
            int count = inputs.Length;
            var locals = new int[size];
            Array.Fill(locals, -1);
            for (int i = 0; i < count; i++) locals[i] = i;
            foreach (var op in compact)
                if (op.Code is Op.Store or Op.Load && locals[op.Value] < 0) locals[op.Value] = count++;
            if (target == null)
            {
                var ids = Enumerable.Range(1, slots.Count - 1).ToArray();
                var report = new Dictionary<string, object>
                {
                    ["inputCells"] = inputs.Length, ["scratchCells"] = count - inputs.Length,
                    ["expandedActivities"] = expansions, ["expansionLimit"] = ExpansionLimit,
                    // Report the portable literal + divide pair even when fused by a target.
                    ["instructions"] = compact.Count + compact.Count(i => i.Code == Op.SmallQuotient),
                    ["readySlots"] = ids.Where(id => reads[Flag(id)] != 0),
                    ["branches"] = compact.Count(i => i.Code == Op.If),
                    ["directComparisons"] = compact.Count(i => i.Code == Op.If && (Op)i.Value is not (Op.Truth or Op.Eqz)),
                    ["intervalTests"] = intervals,
                    ["failureExits"] = compact.Where(i => i.Code == Op.Return && i.Value != 0)
                        .GroupBy(i => i.Value).OrderBy(g => g.Key).Select(g => new { status = g.Key, sites = g.Count() }),
                    ["closedExpressions"] = ids.Where(id => At(id).Form != Monad.Computation.Form.Constant &&
                        Fact(id).Closed.HasValue).Select(id => new
                        {
                            slot = id, operation = At(id).Name,
                            value = Fact(id).Closed!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        }),
                    ["checks"] = DynamicChecks
                        ? visitChecks.Order().Select(id => new { Slot = id, Operation = At(id).Name, Proven = false })
                        : plan.Proof.Checks.Select(c => new { c.Slot, c.Operation, c.Proven })
                };
                if (plan.HasByteConstants || program != null)
                    report["tableReads"] = compact.Count(i => i.Code == Op.ReadTable);
                if (plan.UsesPrimitives)
                    report["primitiveChecks"] = "checked at declared width, no signed interval assumptions";
                if (reducedWords.Count != 0)
                    report["wrappingWords"] = reducedWords.Order().Select(id => new
                    {
                        slot = id, operation = words[id].Operation.ToString(),
                        width = words[id].Width, left = words[id].Left, right = words[id].Right
                    });
                int counts = compact.Count(i => i.Code == Op.PopCount64);
                if (counts > 0) report["populationCounts"] = counts;
                if (plan.UsesIteration)
                    report["iteration"] = new
                    {
                        policy = loops.Keys.Any(id => At(id).Name.StartsWith("IterateBytes.", StringComparison.Ordinal))
                            ? "checked-byte-iteration" : "checked-counted",
                        specializationSlots = activities.Count,
                        backEdges = compact.Count(i => i.Code == Op.Repeat),
                        sites = loops.OrderBy(p => p.Key).Select(p =>
                        {
                            var site = At(p.Key);
                            bool range = Monad.Computation.Iteration.IsRange(site.Name);
                            var row = new Dictionary<string,object>
                            {
                                ["slot"] = p.Key, ["step"] = p.Value.Step, ["bound"] = site.Inputs[range ? 2 : 0],
                                ["seed"] = site.Inputs[1], ["captures"] = site.Inputs.Skip(range ? 3 : 2),
                                ["stepSlots"] = p.Value.Map.Skip(1),
                                ["reset"] = Enumerable.Range(p.Value.First, p.Value.Last - p.Value.First + 1)
                                    .Where(id => reads[Flag(id)] != 0)
                            };
                            if (range) row["start"] = site.Inputs[0];
                            if (states.TryGetValue(p.Key, out var state))
                                row["stateFields"] = state.Fields.Select(f => f.Index);
                            return row;
                        })
                    };
                return report;
            }
            target.Start(inputs.Length, count);
            bool membership = target.UseMembership && !DynamicChecks && plan.Functions.IsEmpty;
            var stream = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(compact);
            for (int i = 0; i < stream.Length; i++)
            {
                var op = stream[i];
                if (membership && op.Code is Op.Load or Op.Constant &&
                    Membership(stream[i..], reads, writes) is { } set)
                {
                    // Mask the shift count explicitly. The full-width unsigned test
                    // excludes negative inputs and high-bit aliases of members.
                    target.Literal(set.Mask);
                    target.Get(locals[set.Input]); target.Literal(63); target.Emit(Op.And);
                    target.Emit(Op.Ushr);
                    target.Get(locals[set.Input]); target.Literal(63); target.Emit(Op.UnsignedLte);
                    target.Emit(Op.And);
                    target.Set(locals[set.Result]);
                    i += set.Length - 1;
                    continue;
                }
                switch (op.Code)
                {
                    case Op.Load: target.Get(locals[op.Value]); break;
                    case Op.Store: target.Set(locals[op.Value]); break;
                    case Op.Constant: target.Literal(op.Value); break;
                    case Op.SmallQuotient: target.SmallQuotient((int)op.Value); break;
                    case Op.ReadTable: target.ReadTable(Table((int)op.Value)); break;
                    case Op.If: target.If((Op)op.Value); break;
                    case Op.Else: target.Else(); break;
                    case Op.End: target.End(); break;
                    case Op.Return: target.Exit((int)op.Value, op.Result < 0 ? -1 : locals[op.Result]); break;
                    default: target.Emit(op.Code); break;
                }
            }
            if (recordSlots != null)
                target.PublishRecord(Array.ConvertAll(recordSlots, slot => locals[slot]));
            return null;
        }

        // A comparison used immediately as a branch can stay native to
        // the target. Equality with zero inverts the preceding condition.
        private static Op Condition(List<Instruction> stream)
        {
            bool invert = false;
            while (stream.Count != 0 && stream[^1].Code == Op.Eqz)
            {
                stream.RemoveAt(stream.Count - 1);
                invert = !invert;
            }
            if (stream.Count != 0)
            {
                var cmp = stream[^1].Code;
                var inverse = cmp switch
                {
                    Op.Eq => Op.Ne, Op.Ne => Op.Eq, Op.Lt => Op.Gte, Op.Gte => Op.Lt,
                    Op.Gt => Op.Lte, Op.Lte => Op.Gt, Op.UnsignedLte => Op.UnsignedGt,
                    Op.UnsignedGt => Op.UnsignedLte, _ => Op.Truth
                };
                if (inverse != Op.Truth)
                {
                    stream.RemoveAt(stream.Count - 1);
                    return invert ? inverse : cmp;
                }
            }
            return invert ? Op.Eqz : Op.Truth;
        }
    }
}
