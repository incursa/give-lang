// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        // A finite writer can keep each generated octet in its producer's
        // ordinary numeric slot. Expand only the private schedule, never the
        // public plan. Visits have distinct slots, while captures keep their
        // original readiness and storage.
        private int ExpandWriterLoops()
        {
            activities.Clear();
            var fields = new Dictionary<int, ImmutableArray<int>>();
            var map = new int[plan.Body.Steps.Length + 1];
            foreach (var row in plan.Body.Steps)
                map[row.Activity.Id] = Expand(row.Activity, map);
            while (slots.Count <= activities.Count)
            {
                slots.Add(0);
                direct.Add(false);
            }
            return map[plan.Body.Result];

            int Add(Activity a)
            {
                if (activities.Count >= ExpansionLimit)
                    throw new InvalidDataException($"GV3011: writer loop expansion exceeds {ExpansionLimit} slots.");
                int id = activities.Count + 1;
                activities.Add(a with { Id = id });
                return id;
            }

            int Constant(int value) => Add(new(0, Form.Constant, "Const", "int", [], [], [], Literal: value));
            int Flag(int test) => Add(new(0, Form.Apply, "Flag", "int", [test], [], []));
            int Select(int test, int yes, int no) =>
                Add(new(0, Form.Select, "Select", At(yes).Type, [test, yes, no], [], []));

            int Expand(Activity source, int[] ids)
            {
                var a = source with
                {
                    Inputs = [.. source.Inputs.Select(i => ids[i])],
                    After = [.. source.After.Select(i => ids[i])],
                    Guards = [.. source.Guards.Select(i => i < 0 ? -ids[-i] : ids[i])]
                };
                if (a.Name == "BlockState")
                {
                    // Construction only settles predecessors. A projection
                    // can still need a field of a much earlier visit.
                    int marker = Add(a with
                    {
                        Form = Form.Constant, Name = "Const", Type = "int", Inputs = [], Literal = 0
                    });
                    fields.Add(marker, a.Inputs);
                    return marker;
                }
                if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
                {
                    int state = a.Inputs[0];
                    int index = int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);
                    return Add(a with { Name = "Copy", Inputs = [fields[state][index]], After = [.. a.After, state] });
                }
                if (Iteration.StepName(a.Name) is { } step)
                    return Loop(a, plan.Functions[step]);
                return Add(a);
            }

            int Loop(Activity call, Plan step)
            {
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    throw new InvalidDataException("GV3011: nested writer loops exceed the available compiler stack.");
                int bound = call.Inputs[0], seed = call.Inputs[1];
                int count = Math.Max(0, At(bound).Literal!.Value);
                if (count > ExpansionLimit)
                    throw new InvalidDataException($"GV3011: writer loop exceeds {ExpansionLimit} visits.");
                int current = seed;
                var visits = new List<(int Index, int Stop, int State)>();
                // Even zero-trip loops must pass the static byte budget for
                // the dormant step. No demand reaches that visit.
                for (int i = 0; i < Math.Max(1, count); i++)
                {
                    int index = Constant(i);
                    var ids = new int[step.Steps.Length + 1];
                    foreach (var row in step.Steps)
                    {
                        var a = row.Activity;
                        if (a.Id == step.Result)
                        {
                            int stop = ids[a.Inputs[0]];
                            current = ids[a.Inputs[1]];
                            // The checked runner settles the signal before
                            // next state, including on the stopping visit.
                            // A BlockState here demands only its marker.
                            int settled = Add(new(0, Form.Apply, "Flag", "int", [stop], [],
                                [.. a.After.Select(p => ids[p]), stop, current]));
                            if (count > 0) visits.Add((index, settled, current));
                        }
                        else ids[a.Id] = a.Form == Form.Argument ? a.Id switch
                        {
                            1 => current,
                            2 => index,
                            _ => call.Inputs[a.Id - 1]
                        } : Expand(a, ids);
                    }
                }

                // Select the last visit once. Every projected field uses
                // that same decision. The limit visit must settle its stop
                // expression even when its value cannot affect the count.
                if (visits.Count == 0)
                {
                    int empty = Add(call with
                    {
                        Name = "Copy", Type = At(seed).Type, Inputs = [seed], After = [.. call.After, bound]
                    });
                    if (fields.TryGetValue(seed, out var deferred)) fields.Add(empty, deferred);
                    return empty;
                }
                int last = Add(new(0, Form.Apply, "Copy", "int", [visits[^1].Index], [], [visits[^1].Stop]));
                for (int i = visits.Count - 2; i >= 0; i--)
                    last = Select(visits[i].Stop, visits[i].Index, last);
                int completion = Add(call with
                {
                    Form = Form.Constant, Name = "Const", Type = "int", Inputs = [], Literal = 0,
                    After = [.. call.After, bound, seed, last]
                });

                var choices = new int[visits.Count - 1];
                int Pick(Func<int, int> read)
                {
                    int chosen = read(current);
                    for (int i = choices.Length - 1; i >= 0; i--)
                    {
                        if (choices[i] == 0)
                            choices[i] = Flag(Add(new(0, Form.Apply, "Same", "bool", [last, visits[i].Index], [], [])));
                        chosen = Select(choices[i], read(visits[i].State), chosen);
                    }
                    return chosen;
                }

                // A field built only by appending has a common prefix across
                // all exits. Emit each suffix once, selected by the already
                // settled last visit. A skipped suffix contributes no bytes,
                // so its concatenation cannot introduce a new units fault.
                int Project(int field)
                {
                    int Read(int state) => fields[state][field];
                    if (visits.Count < 2 || !AppendOnly(step, field)) return Pick(Read);
                    int text = Add(new(0, Form.Constant, "Text", "text", [], [], []) { Text = "" });
                    int none = Add(new(0, Form.Apply, "Utf8", "bytes", [text], [], []));
                    int prefix = Read(visits[0].State);
                    for (int i = 1; i < visits.Count; i++)
                    {
                        int entered = Flag(Add(new(0, Form.Apply, "AtLeast", "bool", [last, visits[i].Index], [], [])));
                        int suffix = At(Read(visits[i].State)).Inputs[1];
                        int selected = Select(entered, suffix, none);
                        prefix = Add(new(0, Form.Apply, "ConcatBytes", "bytes", [prefix, selected], [], []));
                    }
                    return prefix;
                }
                if (fields.TryGetValue(seed, out var initial))
                {
                    fields.Add(completion, [.. Enumerable.Range(0, initial.Length).Select(Project)]);
                    return completion;
                }
                return Add(call with { Name = "Copy", Inputs = [Pick(id => id)], After = [completion] });
            }
        }

        // Only factor a plain append whose prefix and result have no
        // other readers. Extra guards, predecessors or consumers require
        // the general path, where the original visit still owns its value.
        private static bool AppendOnly(Plan step, int field)
        {
            var state = step.Steps[step.Steps[^1].Activity.Inputs[1] - 1].Activity;
            if (state.Name != "BlockState") return false;
            var append = step.Steps[state.Inputs[field] - 1].Activity;
            if (append is not { Name: "ConcatBytes", After.IsEmpty: true, Guards.IsEmpty: true }) return false;
            var prior = step.Steps[append.Inputs[0] - 1].Activity;
            if (prior is not { Inputs: [1], After.IsEmpty: true, Guards.IsEmpty: true } ||
                prior.Name != "BlockField." + field.ToString(CultureInfo.InvariantCulture)) return false;
            int reads = 0;
            foreach (var row in step.Steps)
            {
                var a = row.Activity;
                if (a.Id != prior.Id && a.Name == prior.Name && a.Inputs is [1]) return false;
                foreach (int input in a.Inputs)
                    if (input == prior.Id || input == append.Id) reads++;
                if (a.After.Contains(prior.Id) || a.After.Contains(append.Id)) return false;
            }
            return reads == 2;
        }
    }
}
