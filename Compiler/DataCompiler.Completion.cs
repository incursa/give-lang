// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // A serial statement can require all the arms of an earlier branch
        // to settle. A guarded arm cannot itself be a parameter. A lazy
        // constant with the same ordered After list can cross the call and
        // still skip inactive arms and demand whole records. Share only
        // identical slices, in place, never the union of several lists.
        private static Region? InsertCompletions(int first, Region region,
            ref ImmutableArray<Activity> body, ref TextSpan[]? origins, ref int result,
            ref int budget, out int start)
        {
            start = first;
            int end = region.End;
            var before = new List<ImmutableArray<int>>();
            var inside = new List<ImmutableArray<int>>();
            var slices = new (int Offset, int Count, int Slot)[body.Length + 1];
            for (int id = first; id <= body.Length; id++)
            {
                var after = body[id - 1].After.AsSpan();
                budget -= 1 + after.Length;
                if (budget < 0) return null;
                // Inside the cut, bring earlier completions in as parameters.
                // Outside it, project the cut's completions as lazy results.
                bool incoming = id <= end;
                int low = incoming ? 1 : first;
                int high = incoming ? first - 1 : end;
                int pos = 0;
                while (pos < after.Length && (after[pos] < low || after[pos] > high)) pos++;
                if (pos == after.Length) continue;
                int stop = pos + 1;
                while (stop < after.Length && after[stop] >= low && after[stop] <= high) stop++;
                foreach (int prior in after[stop..])
                    if (prior >= low && prior <= high) return null;

                var group = after[pos..stop];
                if (group.Length > MaxSteps) return null;
                var list = incoming ? before : inside;
                int slot = 0;
                while (slot < list.Count && !list[slot].AsSpan().SequenceEqual(group)) slot++;
                if (slot == list.Count)
                {
                    int used = incoming ? region.Arguments.Length : region.Results.Length;
                    if (slot + used >= MaxParameters) return null;
                    list.Add([.. group]);
                }
                slices[id] = (pos, stop - pos, slot);
            }

            int results = region.Results.Length + inside.Count;
            if (results is 0 or > MaxParameters ||
                end - first <= before.Count + (results > 1 ? results : 0)) return null;

            int offset = before.Count, extra = offset + inside.Count;
            int Map(int id) => id < first ? id : id <= end ? id + offset : id + extra;
            var guards = body[first - 1].Guards;
            var expanded = ImmutableArray.CreateBuilder<Activity>(body.Length + extra);
            TextSpan[]? spans = origins == null ? null : new TextSpan[body.Length + extra];
            foreach (var a in body)
            {
                if (a.Id == first) Add(before);
                var (position, count, index) = slices[a.Id];
                var after = ImmutableArray.CreateBuilder<int>();
                for (int j = 0; j < a.After.Length; ++j)
                {
                    if (count != 0 && j == position)
                    {
                        after.Add((a.Id <= end ? first : end + offset + 1) + index);
                        j += count - 1;
                    }
                    else after.Add(Map(a.After[j]));
                }
                if (spans != null) spans[expanded.Count] = origins![a.Id - 1];
                expanded.Add(a with
                {
                    Id = Map(a.Id), Inputs = [.. a.Inputs.Select(Map)],
                    Guards = [.. a.Guards.Select(g => Math.Sign(g) * Map(Math.Abs(g)))],
                    After = after.DrainToImmutable()
                });
                if (a.Id == end) Add(inside);
            }
            start = first + offset;
            result = Map(result);
            origins = spans;
            body = expanded.MoveToImmutable();
            return new(end + extra,
                [.. region.Arguments, .. Enumerable.Range(first, offset)],
                [.. region.Results.Select(Map), .. Enumerable.Range(end + offset + 1, inside.Count)]);

            void Add(List<ImmutableArray<int>> groups)
            {
                foreach (var group in groups)
                    expanded.Add(new(expanded.Count + 1, Form.Constant, "Const", "int", [], guards,
                        [.. group.Select(Map)], Literal: 0));
            }
        }
    }
}
