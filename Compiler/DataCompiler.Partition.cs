// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private sealed record Region(int End, int[] Arguments, int[] Results);

        // When a guard spans every suffix cut, keep it on the call instead.
        // A branch may update several locals. A private record holds their
        // original producers so projecting one never forces the others.
        private static ImmutableArray<NamedPlan> PartitionRegions(string name, ImmutableArray<Activity> body,
            int result, ApplicationSites? sites, TextSpan[]? spans, int parameters, bool frozen)
        {
            var plans = ImmutableArray.CreateBuilder<NamedPlan>();
            TextSpan[]? origins = null;
            if (spans != null)
            {
                origins = new TextSpan[body.Length];
                spans.CopyTo(origins, parameters);
            }
            int budget = MaxSteps * 4096;
            bool join = false;
            int cursor = 1;
            while (body.Length > MaxSteps)
            {
                var cuts = FindCuts();
                if (cuts.Count == 0)
                {
                    if (budget < 0) break;
                    // An inner branch can make the enclosing region fit.
                    // Revisit it only once the forward scan stops shrinking.
                    if (join && cursor > 1) { cursor = 1; continue; }
                    if (join || !body.Any(a => !a.After.IsEmpty)) break;
                    // The ordinary cuts leave After lists intact. Try
                    // sharing an ordered completion only as a last resort.
                    join = true;
                    continue;
                }
                Extract(cuts);
            }
            var entry = Plan.Create(body, result);
            plans.Add(new(name, entry));
            sites?.RememberPart(entry, origins!, frozen);
            return plans.ToImmutable();

            Dictionary<int, Region> FindCuts()
            {
                var last = new int[body.Length + 1];
                foreach (var a in body)
                {
                    foreach (int input in a.Inputs) last[input] = a.Id;
                    foreach (int g in a.Guards) last[Math.Abs(g)] = a.Id;
                    if (!join) foreach (int id in a.After) last[id] = a.Id;
                }
                last[result] = body.Length + 1;

                var candidates = new List<(int Start, int End, int Saving)>();
                var inputs = new HashSet<int>();
                var outputs = new HashSet<int>();
                int covered = cursor - 1;
                // Leave room for incoming cells, shared completions and a
                // possible return record. Try one such cut at a time.
                int width = join ? MaxSteps - 2 * MaxParameters - 1 : MaxSteps;
                foreach (var first in body)
                {
                    if (first.Form == Form.Argument || first.Id <= covered) continue;
                    int start = first.Id, blocked = 0, records = 0, best = 0, end = 0;
                    bool invalidInput = false;
                    inputs.Clear();
                    outputs.Clear();
                    var prefix = first.Guards;
                    for (int i = start; i <= body.Length && i < start + width; ++i)
                    {
                        var a = body[i - 1];
                        if (a.Name is "IterationResult" or "BlockResult" ||
                            !a.Guards.AsSpan().StartsWith(prefix.AsSpan())) break;
                        // Keep an indexed read with its bounds check. Only a
                        // completion outside the region needs a shared gate.
                        if (!join)
                        {
                            foreach (int id in a.After)
                            {
                                if (id < start) { invalidInput = true; break; }
                                if (--budget < 0) return [];
                                Use(id, i);
                            }
                            if (invalidInput) break;
                        }
                        budget -= 1 + a.Inputs.Length + a.Guards.Length - prefix.Length;
                        if (budget < 0) return [];
                        foreach (int id in a.Inputs) Use(id, i);
                        foreach (int g in a.Guards.AsSpan(prefix.Length..)) Use(Math.Abs(g), i);
                        int size = i - start + 1 + inputs.Count;
                        if (invalidInput || inputs.Count > MaxParameters || size > MaxSteps) break;
                        if (last[i] > i)
                        {
                            outputs.Add(i);
                            if (DirectRecord(a)) records++;
                            else if (!CanPack(a))
                            {
                                // A guarded arm must meet its Select inside
                                // the cut. Stop when it cannot possibly fit.
                                if (last[i] - start + 1 + (join ? 0 : inputs.Count) > width) break;
                                blocked++;
                            }
                        }
                        int saving = i - start - (outputs.Count == 1 ? 0 : outputs.Count);
                        if (blocked != 0 || records != 0 && outputs.Count > 1 ||
                            !join && outputs.Count == 0 || saving <= best ||
                            outputs.Count > 1 && size == MaxSteps) continue;
                        best = saving;
                        end = i;
                    }
                    if (end != 0) candidates.Add((start, end, best));
                    // On long runs avoid rediscovering nearly identical full
                    // cuts at every slot. Still compare the final alternatives
                    // when a single cut could finish the job.
                    if (join && best >= width / 2) break;
                    if (body.Length > 2 * MaxSteps && best >= MaxSteps - MaxParameters)
                        covered = end;

                    // An argument must be visible at the call. Every result
                    // must be available on that same path. Block state stays
                    // private to its iteration, never crossing a call port.
                    // A single result keeps its nominal record port. Packing
                    // multiple results (including completions) needs scalar fields.
                    bool DirectRecord(Activity a) => !join && a.Guards.Length == prefix.Length &&
                        a.Type.StartsWith("record.", StringComparison.Ordinal);

                    bool CanPack(Activity a) => a.Guards.Length == prefix.Length &&
                        (a.Type is "int" or "long" or "bool" or "bytes" or "text" or "lines" || Integral.Extended(a.Type));

                    void Use(int id, int consumer)
                    {
                        var producer = body[id - 1];
                        if (id < start)
                        {
                            if (inputs.Add(id) && (producer.Type.StartsWith("locals.", StringComparison.Ordinal) ||
                                !prefix.AsSpan().StartsWith(producer.Guards.AsSpan()))) invalidInput = true;
                        }
                        else if (last[id] == consumer && outputs.Remove(id))
                        {
                            if (DirectRecord(producer)) records--;
                            else if (!CanPack(producer)) blocked--;
                        }
                    }
                }

                var used = new bool[body.Length + 1];
                var selected = new Dictionary<int, Region>();
                int remaining = body.Length;
                // Leave small predicates together when another pass can
                // capture the entire decision after its innermost cut.
                int minimum = candidates.Count == 0 ? 1 : Math.Max(1, candidates.Max(c => c.Saving) / 2);
                // If one move suffices, favor a call that can itself be
                // skipped on an unselected path over a larger eager cut.
                foreach (var cut in candidates.OrderByDescending(c => c.Saving >= body.Length - MaxSteps
                    ? body[c.Start - 1].Guards.Length : 0).ThenByDescending(c => c.Saving))
                {
                    if (cut.Saving < minimum && cut.Saving < body.Length - MaxSteps) break;
                    var slots = used.AsSpan(cut.Start, cut.End - cut.Start + 1);
                    if (slots.Contains(true)) continue;
                    inputs.Clear();
                    outputs.Clear();
                    int skip = body[cut.Start - 1].Guards.Length;
                    for (int i = cut.Start; i <= cut.End; ++i)
                    {
                        var a = body[i - 1];
                        foreach (int id in a.Inputs) if (id < cut.Start) inputs.Add(id);
                        foreach (int g in a.Guards.AsSpan(skip..))
                            if (Math.Abs(g) < cut.Start) inputs.Add(Math.Abs(g));
                        if (last[i] > cut.End) outputs.Add(i);
                    }
                    var region = new Region(cut.End, [.. inputs.Order()], [.. outputs.Order()]);
                    if (join)
                    {
                        if (InsertCompletions(cut.Start, region, ref body, ref origins, ref result,
                            ref budget, out int start) is not { } expanded)
                        {
                            if (budget < 0) return [];
                            continue;
                        }
                        selected.Add(start, expanded);
                        cursor = start + 1 + (expanded.Results.Length > 1 ? expanded.Results.Length : 0);
                        return selected;
                    }
                    selected.Add(cut.Start, region);
                    slots.Fill(true);
                    remaining -= cut.Saving;
                    if (remaining <= MaxSteps) break;
                }
                return selected;
            }

            void Extract(Dictionary<int, Region> cuts)
            {
                var outer = ImmutableArray.CreateBuilder<Activity>();
                var original = origins == null ? null : new List<TextSpan>();
                int[] mapped = new int[body.Length + 1];
                for (int i = 1; i <= body.Length; ++i)
                {
                    var first = body[i - 1];
                    if (!cuts.TryGetValue(i, out var cut))
                    {
                        original?.Add(origins![i - 1]);
                        mapped[i] = outer.Count + 1;
                        outer.Add(Remap(first, outer.Count + 1, id => mapped[id], 0));
                        continue;
                    }
                    string target = name + ".Region.P" + plans.Count.ToString(CultureInfo.InvariantCulture);
                    var inner = ImmutableArray.CreateBuilder<Activity>();
                    var innerSpans = origins == null ? null : new List<TextSpan>();
                    foreach (int id in cut.Arguments)
                    {
                        innerSpans?.Add(default);
                        inner.Add(new(inner.Count + 1, Form.Argument, "Parameter", body[id - 1].Type, [], [], [], Literal: inner.Count));
                    }
                    int Local(int id) => id < i ? Array.IndexOf(cut.Arguments, id) + 1 : id - i + cut.Arguments.Length + 1;
                    for (int j = i; j <= cut.End; ++j)
                    {
                        innerSpans?.Add(origins![j - 1]);
                        inner.Add(Remap(body[j - 1], inner.Count + 1, Local, first.Guards.Length));
                    }
                    int output = Local(cut.Results[0]);
                    string type = body[cut.Results[0] - 1].Type;
                    if (cut.Results.Length > 1)
                    {
                        type = "record.Values" + string.Concat(cut.Results.Select((id, k) =>
                            ".v" + k.ToString(CultureInfo.InvariantCulture) + "." + body[id - 1].Type)) + "@unit." + target;
                        output = inner.Count + 1;
                        innerSpans?.Add(default);
                        inner.Add(new(output, Form.Apply, "Record", type, [.. cut.Results.Select(Local)], [], []));
                    }
                    var plan = Plan.Create(inner.ToImmutable(), output);
                    plans.Add(new(target, plan));
                    sites?.RememberPart(plan, innerSpans!.ToArray(), frozen);
                    int call = outer.Count + 1;
                    ImmutableArray<int> guards = [.. first.Guards.Select(g => Math.Sign(g) * mapped[Math.Abs(g)])];
                    original?.Add(default);
                    outer.Add(new(call, Form.Apply, "call." + target, type,
                        [.. cut.Arguments.Select(id => mapped[id])], guards, []));
                    if (cut.Results.Length == 1) mapped[cut.Results[0]] = call;
                    else for (int k = 0; k < cut.Results.Length; ++k)
                    {
                        int id = cut.Results[k];
                        mapped[id] = outer.Count + 1;
                        original?.Add(default);
                        outer.Add(new(outer.Count + 1, Form.Apply, "Field." + k.ToString(CultureInfo.InvariantCulture),
                            body[id - 1].Type, [call], guards, []));
                    }
                    i = cut.End;
                }
                result = mapped[result];
                body = outer.ToImmutable();
                origins = original?.ToArray();
            }

            static Activity Remap(Activity a, int id, Func<int, int> map, int prefix) => a with
            {
                Id = id, Inputs = [.. a.Inputs.Select(map)], After = [.. a.After.Select(map)],
                Guards = [.. a.Guards.Skip(prefix).Select(g => Math.Sign(g) * map(Math.Abs(g)))]
            };
        }
    }
}
