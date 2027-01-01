// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;

namespace Monad.Computation;

// The same step can serve two callers that read different fields. Compute
// this summary from a verified *call site*, before specializing its slots.
// It contains no execution data or claims about which branch will run.
internal readonly struct BlockUse
{
    internal ImmutableArray<int> Fields { get; }
    private readonly ImmutableArray<(int Slot, int Field)> reads;

    // Conservative count for late release in a retained visit. Include
    // dormant projections too. Zero disables counting when the prior
    // tuple can escape or a projection is not the only way to read it.
    internal int PriorProjections { get; }
    private readonly ImmutableArray<Progression?> counters;

    // A delayed expression may only start at a previously verified int literal.
    private readonly Plan? step;
    private readonly ImmutableArray<int?> seeds;

    private BlockUse(ImmutableArray<int> fields, ImmutableArray<(int, int)> reads = default,
        ImmutableArray<Progression?> counters = default, Plan? step = null, ImmutableArray<int?> seeds = default,
        int priorProjections = 0) =>
        (Fields, this.reads, this.counters, this.step, this.seeds, PriorProjections) =
        (fields, reads, counters, step, seeds, priorProjections);

    // A visited step can leave a field suspended for the entire loop.
    // For a literal seed and a constant signed increment, retain just the
    // visit ordinal until the old value is actually read. All earlier values
    // are in range by monotonicity. Leave the first potentially overflowing
    // operation (and every subsequent update) in the normal demand graph.
    private readonly record struct Progression(int Seed, long Delta)
    {
        internal long LastSafe { get; } = Delta switch
        {
            > 0 => ((long)int.MaxValue - Seed) / Delta,
            < 0 => ((long)Seed - int.MinValue) / -Delta,
            _ => long.MaxValue
        };
    }

    internal interface IPrior
    {
        int Read(int field);
    }

    internal sealed class Prior : IPrior
    {
        private readonly BlockUse use;
        private readonly long count;
        internal Prior(BlockUse use, long count) => (this.use, this.count) = (use, count);
        public int Read(int field)
        {
            var rule = use.counters[field] ?? throw new InvalidOperationException("Missing accumulator rule.");
            return checked((int)(rule.Seed + rule.Delta * count));
        }
    }

    // Execute this only after all visit roots settle. Never ask a cell
    // for a value to make the decision. A diagnostic execution that needs
    // every operation can still discard a fully consumed input.
    internal bool Release<T>(T visit, Func<T, int, bool> settled, long ordinal, bool summarize, out object? input)
    {
        input = null;
        if (reads.IsDefault) return false;
        bool pending = false;
        foreach (var (slot, field) in reads)
        {
            if (settled(visit, slot)) continue;
            if (!summarize || counters.IsDefault || counters[field] is not { } rule || ordinal > rule.LastSafe)
                return false;
            pending = true;
        }
        if (pending) input = new Prior(this, ordinal);
        return true;
    }

    internal readonly record struct Update(Plan Body, int Field, int Read, int Initial, int Output);

    // A single outstanding projection can keep every preceding frame alive.
    // Leave other patterns to the ordinary scheduler. This only identifies
    // a possible input. It does not authorize moving or evaluating a step.
    internal bool SinglePending<T>(T visit, Func<T, int, bool> settled, out Update update)
    {
        update = default;
        if (seeds.IsDefault) return false;
        foreach (var (slot, field) in reads)
        {
            if (settled(visit, slot)) continue;
            if (update.Read != 0 || seeds[field] is not int start) return false;
            var result = step!.Steps[step.Result - 1].Activity;
            int output = step.Steps[result.Inputs[1] - 1].Activity.Inputs[field];
            update = new(step, field, slot, start, output);
        }
        return update.Read != 0;
    }

    // Default reads mean the previous tuple itself can escape.
    // An empty list means that no projection of that tuple is needed.
    internal static BlockUse Analyze(Plan caller, Activity call, Plan body)
    {
        if (!Iteration.Locals(call.Type)) return default;
        int width = call.Type.AsSpan(7).Count('.') + 1;
        var terminal = body.Steps[body.Result - 1].Activity;
        var next = body.Steps[terminal.Inputs[1] - 1].Activity;
        if (next.Name != "BlockState") return Whole();

        // A completion edge, a forwarded tuple or a seed of a later loop
        // may force every field. In particular, a serial use can observe
        // a fault that an ordinary final projection would leave dormant.
        ulong fields = 0;
        var pending = new Stack<int>();
        foreach (var step in caller.Steps)
        {
            var a = step.Activity;
            if (a.After.Contains(call.Id) || a.Inputs.Contains(call.Id) && !Projection(a))
            {
                // The final tuple escapes. The *prior* tuple may still
                // become unreachable once the step settles its reads.
                for (int i = 0; i < width; i++) Include(i);
                break;
            }
            if (Projection(a) && a.Inputs[0] == call.Id) Include(Index(a));
        }

        // A projection of the prior tuple is the only operation for
        // which settlement proves we can forget the prior tuple. Check
        // this even for unused aliases and private nested loops.
        int projections = 0;
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            if (a.After.Contains(1)) return Whole();
            if (!a.Inputs.Contains(1)) continue;
            if (!Projection(a)) return Whole();
            projections++;
        }

        // The step result asks for the stop decision and the new tuple.
        // Capture of the tuple itself does not ask for any of its fields.
        // Every other root (including a separate effect) is mandatory.
        foreach (int root in body.Roots) pending.Push(root);
        var seen = new bool[body.Steps.Length + 1];
        var reads = ImmutableArray.CreateBuilder<(int, int)>();
        while (pending.TryPop(out int id))
        {
            if (seen[id]) continue;
            seen[id] = true;
            var step = body.Steps[id - 1];
            var a = step.Activity;
            if (step.Previous is int previous) pending.Push(previous);
            if (!step.Predecessors.IsDefault)
                foreach (int edge in step.Predecessors) pending.Push(edge);
            foreach (int edge in a.Guards) pending.Push(Math.Abs(edge));
            foreach (int edge in a.After)
            {
                if (edge == next.Id) return Whole();
                pending.Push(edge);
            }
            if (id == next.Id) continue;
            if (Projection(a) && a.Inputs[0] == 1)
            {
                reads.Add((id, Index(a)));
                Include(Index(a));
            }
            foreach (int edge in a.Inputs)
            {
                if (edge == next.Id && id != terminal.Id) return Whole();
                pending.Push(edge);
            }
        }
        int?[]? seeds = null;
        var progressions = Progressions();
        return new([.. Enumerable.Range(0, width).Where(i => (fields & (1UL << i)) != 0)],
            reads.ToImmutable(), progressions, body, seeds == null ? default : [.. seeds], projections);

        void Include(int index)
        {
            ulong bit = 1UL << index;
            if ((fields & bit) != 0) return;
            fields |= bit;
            // A demanded field in one visit can read a *different* field
            // from the previous visit. Follow these edges to a fixed point.
            pending.Push(next.Inputs[index]);
        }

        ImmutableArray<Progression?> Progressions()
        {
            var seed = caller.Steps[call.Inputs[1] - 1].Activity;
            if (seed.Name != "BlockState") return default;
            Progression?[]? rules = null;
            for (int i = 0; i < width; i++)
            {
                if ((fields & (1UL << i)) == 0) continue;
                var initial = caller.Steps[seed.Inputs[i] - 1];
                // A serial seed can have barriers. Its captured literal
                // is usable only if the seed already demanded it.
                if (initial.Activity is not { Form: Form.Constant, Name: "Const", Type: "int",
                        Literal: int start, Guards.IsEmpty: true } ||
                    !Plain(initial) && !seed.After.Contains(initial.Activity.Id)) continue;
                (seeds ??= new int?[width])[i] = start;
                var update = body.Steps[next.Inputs[i] - 1];
                if (!Plain(update) || update.Activity is not
                    { Name: "Add" or "Sub", Type: "int", Inputs: [var left, var right] } op) continue;
                if (op.Name == "Add" && Literal(body, left) != null) (left, right) = (right, left);
                if (Literal(body, right) is not int delta) continue;
                var source = body.Steps[left - 1];
                if (!Plain(source) || !Projection(source.Activity) || source.Activity.Inputs is not [1] ||
                    Index(source.Activity) != i) continue;
                (rules ??= new Progression?[width])[i] = new(start, op.Name == "Add" ? delta : -(long)delta);
            }
            return rules == null ? default : [.. rules];

            static bool Plain(Step step) => step is { Previous: null, Predecessors.IsDefaultOrEmpty: true,
                Activity: { Effect: Effect.Pure, Guards.IsEmpty: true, After.IsEmpty: true } };
            static int? Literal(Plan plan, int id) => plan.Steps[id - 1] is
                { Activity: { Form: Form.Constant, Type: "int", Name: "Const", Literal: int n } } step && Plain(step)
                    ? n : null;
        }

        BlockUse Whole() => new([.. Enumerable.Range(0, width)]);
        static bool Projection(Activity a) => a.Name.StartsWith("BlockField.", StringComparison.Ordinal);
        static int Index(Activity a) => int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);
    }
}
