// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Data;

namespace Monad.DataMemory;

// Calculate intervals offline. Event order supplies the schedule, fixtures supply
// predicate outcomes. No value previews, live counters or scheduler state are inputs.
internal sealed record LastUse(int[] Birth, int[] End, int[] HoldAll)
{
    public static LastUse Measure(DataGraph graph, DataEvent[] events, IReadOnlyDictionary<int, bool> truth)
    {
        int slots = graph.Nodes.Length + 1;
        var birth = Enumerable.Repeat(-1, slots).ToArray();
        var finish = Enumerable.Repeat(-1, slots).ToArray();
        var hold = new int[events.Length];
        int produced = 0, publish = -1;
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i];
            if (e.Index != i || (uint)e.Id >= slots)
                throw new InvalidDataException($"Bad event {i}.");
            if (e.Kind == "publish") publish = i;
            if (e.Kind is "input" or "ok")
            {
                birth[e.Id] = i;
                produced++;
            }
            if (e.Kind is "input" or "ok" or "skipped" or "failed" or "blocked" or "canceled")
            {
                if (finish[e.Id] >= 0) throw new InvalidDataException($"Duplicate terminal for {e.Id}.");
                finish[e.Id] = i;
            }
            hold[i] = e.Kind == "drain" ? 0 : produced;
        }
        if (finish.Contains(-1)) throw new InvalidDataException("Incomplete trace.");

        // All users have larger IDs. Propagate the latest possible use down each
        // edge once. A prerequisite can force evaluation without consuming a value.
        var value = Enumerable.Repeat(-1, slots).ToArray();
        var status = Enumerable.Repeat(-1, slots).ToArray();
        value[graph.Result] = publish >= 0 ? publish : finish[graph.Result];
        foreach (var node in graph.Nodes.Reverse())
        {
            int until = Math.Min(finish[node.Id], Math.Max(value[node.Id], status[node.Id]));
            if (until < 0) continue;
            foreach (int guard in node.Guards)
            {
                int id = Math.Abs(guard);
                // A forced skip still consults its predicate. A false guard
                // shortens the lifetime of later guards and operands only.
                Use(id, until);
                if (birth[id] >= 0 && truth[id] != (guard > 0))
                    until = Math.Min(until, birth[id]);
            }
            foreach (int prior in node.After) status[prior] = Math.Max(status[prior], until);
            if (node.Op == "Select" && birth[node.Inputs[0]] >= 0)
            {
                int predicate = node.Inputs[0];
                Use(predicate, until);
                Use(node.Inputs[truth[predicate] ? 1 : 2], until);
                Use(node.Inputs[truth[predicate] ? 2 : 1], Math.Min(until, birth[predicate]));
            }
            else foreach (int input in node.Inputs) Use(input, until);
        }

        // A materialization is visible at least on its own event, even if late.
        for (int i = 0; i < slots; i++) value[i] = Math.Max(value[i], birth[i]);
        return new(birth, value, hold);

        void Use(int id, int through) => value[id] = Math.Max(value[id], through);
    }

    public int[] Profile()
    {
        var delta = new int[HoldAll.Length + 1];
        for (int id = 0; id < Birth.Length; id++)
        {
            if (Birth[id] < 0) continue;
            delta[Birth[id]]++;
            delta[End[id] + 1]--;
        }
        for (int i = 1; i < delta.Length; i++) delta[i] += delta[i - 1];
        return delta[..^1];
    }

    public static void Verify(DataReport report, int[] expected)
    {
        foreach (var e in report.Events)
            if (e.Live != expected[e.Index])
                throw new Mismatch($"event {e.Index} {e.Kind}({e.Id}) expected {expected[e.Index]} live, got {e.Live}");
        if (report.PeakLive != expected.Max())
            throw new Mismatch($"expected peak {expected.Max()}, got {report.PeakLive}");
    }

    internal sealed class Mismatch(string message) : Exception(message);
}
