// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

// Unrounded magnitude for the whole invocation. Keep both factors for
// the evidence, including when two sites have different denominators.
internal readonly record struct DeltaLimit(Int128 Numerator, long Denominator)
{
    // The comparison and the checked difference are independent obligations.
    // Widen before subtracting a signed threshold, including Int32.MinValue.
    internal bool Fits(int limit, int minimum = 1) =>
        limit > 0 && Denominator > 0 &&
        Numerator <= (Int128)Denominator * Math.Min((long)limit - minimum, int.MaxValue - limit);
}

public static partial class ScalarRunner
{
    // Admission may follow an exact signed comparison in this invocation.
    // Never ask the evaluator for its operands. In particular a bound on
    // a computation, or either loop result, cannot choose a branch.
    private static bool? ParentTruth(Activity a, ReadOnlySpan<Ratio> values, ReadOnlySpan<bool?> truth)
    {
        var ids = a.Inputs;
        if (a.Name is "Truth" or "Flag" or "Copy") return truth[ids[0]];
        if (a.Name == "Not") return !truth[ids[0]];
        if (ids is not [int x, int y] || values[x].ExactValue is not int left ||
            values[y].ExactValue is not int right) return null;
        return a.Name switch
        {
            "Less" => left < right,
            "AtMost" => left <= right,
            "Greater" => left > right,
            "AtLeast" => left >= right,
            "Same" => left == right,
            "Different" => left != right,
            _ => null
        };
    }

    private static bool InScope(Activity a, int exhaustion, ReadOnlySpan<bool?> truth)
    {
        foreach (int g in a.Guards)
        {
            // Conditional on proving the second loop reachable below.
            if (g == -exhaustion) continue;
            if (truth[Math.Abs(g)] != (g > 0)) return false;
        }
        return true;
    }

    // A supplied magnitude can bound arithmetic but only a settled
    // value can select an arm or establish a nonzero divisor.
    private static void ParentFacts(Plan root, object[] fields, int exhaustion,
        Span<Ratio> parent, Span<int> origin, int supplied = 0, Ratio fact = default)
    {
        Span<bool?> truth = stackalloc bool?[parent.Length];
        truth.Clear();
        parent.Clear();
        origin.Clear();
        foreach (var row in root.Steps)
        {
            var a = row.Activity;
            if (!InScope(a, exhaustion, truth)) continue;
            if (a.Id == supplied) parent[a.Id] = fact;
            else if (Projection(a) && Plain(a))
            {
                origin[a.Id] = a.Id;
                if (a.Type == "int") parent[a.Id] = Ratio.Leaf((int)Project(a, fields));
            }
            else if (a.Form == Form.Constant && a.Type == "int")
                parent[a.Id] = Ratio.Leaf(a.Literal!.Value);
            else if (a.Name == "Copy")
            {
                origin[a.Id] = origin[a.Inputs[0]];
                parent[a.Id] = parent[a.Inputs[0]];
            }
            else if (a.Form == Form.Select && a.Type == "int" && truth[a.Inputs[0]] is bool take)
                parent[a.Id] = parent[a.Inputs[take ? 1 : 2]];
            else if (Arithmetic(a)) parent[a.Id] = Ratio.Transfer(a, new(parent));

            truth[a.Id] = parent[a.Id].ExactValue is int n ? n != 0 : ParentTruth(a, parent, truth);
        }
    }

    // Carried has already checked the pure byte reductions and direct
    // state edge. Require an unconditional zero seed, then an early return
    // on exhaustion. The other arm must demand the second loop first.
    private static bool TrySplit(Plan root, PairSite first, PairSite second, int intervening,
        object[] fields, PairEvidence evidence, out Split split)
    {
        split = default;
        Activity Get(int id) => root.Steps[id - 1].Activity;
        var seed = Get(first.Call.Inputs[1]);
        var result = Get(root.Result);
        if (!Plain(first.Call) || !Plain(seed) || seed is not { Form: Form.Constant, Type: "int", Literal: 0 } ||
            !Plain(result) || result.Form != Form.Select) return false;
        var tail = Get(result.Inputs[2]);

        // The lowered return flag selects a nonzero code or zero. Only
        // the zero arm is reachable under the strict bound below.
        var guard = Get(result.Inputs[0]);
        if (!Plain(guard) || guard.Form != Form.Select ||
            !second.Call.Guards.AsSpan().SequenceEqual([-guard.Id])) return false;
        var yes = Get(guard.Inputs[1]);
        var no = Get(guard.Inputs[2]);
        var flag = Get(guard.Inputs[0]);
        if (!Plain(yes) || !Plain(no) || !Plain(flag) ||
            yes is not { Form: Form.Constant, Literal: not null and not 0 } ||
            no is not { Form: Form.Constant, Literal: 0 } || flag.Name != "Flag") return false;
        var test = Get(flag.Inputs[0]);
        if (!Plain(test) || test.Name != "AtLeast" || test.Inputs[0] != first.Call.Id) return false;
        var ceiling = Get(test.Inputs[1]);
        if (!Plain(ceiling) || !Projection(ceiling)) return false;
        int limit = (int)Project(ceiling, fields);
        if (limit <= 0) return false;

        // Unknown slots (including loop results and unresolved choices)
        // cannot supply a source, seed, limit or arithmetic capture.
        Span<Ratio> parent = stackalloc Ratio[root.Steps.Length + 1];
        Span<int> origin = stackalloc int[parent.Length];
        ParentFacts(root, fields, guard.Id, parent, origin);

        // Both schedules need this strict path. In the first, only the
        // producer must fit, and the consumer keeps its actual seed.
        Activity head = tail;
        int sibling = 0;
        while (head.Id != second.Call.Id)
        {
            if (!Arithmetic(head) && head.Name != "Copy" ||
                !Plain(head) && !head.Guards.AsSpan().SequenceEqual(second.Call.Guards.AsSpan())) return false;
            // Only the nearest strict right operand must be evaluated
            // after a successful consumer. A later join may never run.
            if (Arithmetic(head)) sibling = head.Inputs[1];
            head = Get(head.Inputs[0]);
        }
        if (!Magnitude(first, ceiling.Id, origin, parent, out var left)) return false;
        int aCount = ((byte[])Project(Get(origin[first.Call.Inputs[0]]), fields)).Length;
        if (aCount == 0) return false;
        if (intervening > 0)
        {
            int condition = 0, minimum = 0;
            if (sibling != 0 && Get(sibling).Form == Form.Select)
                (sibling, condition, minimum) = RemainingArm(root, Get(sibling), second.Call, ceiling.Id, parent);
            var boundFirst = new DeltaLimit((Int128)left.N * aCount, left.D);
            if (boundFirst.Fits(limit) &&
                RequiredReduction(root, second, guard.Id, ceiling.Id, fields, sibling,
                    out int required, out bool independent))
            {
                evidence.Fork = (required, boundFirst);
                var next = independent
                    ? new Continuation(second, sibling, ceiling.Id, left, aCount, condition, minimum) : null;
                split = new(required, guard.Id, Finish.ResumePrerequisite, next);
                return true;
            }
        }

        if (!StrictSuffix(root, tail, second.Call, intervening, origin) ||
            !Magnitude(second, ceiling.Id, origin, parent, out var right)) return false;
        int bCount = ((byte[])Project(Get(origin[second.Call.Inputs[0]]), fields)).Length;
        if (bCount == 0) return false;
        // Bound all prefixes without reading any item. Cross-multiply
        // different scales only after applying each length to its own term.
        var bound = Ratio.Sum(left, right, aCount, bCount);
        evidence.Candidate = (new(left.N, left.D), new(right.N, right.D), bound);
        if (!bound.Fits(limit)) return false;
        evidence.DeltaBound = bound;
        split = new(second.Call.Id, first.Call.Id, tail.Id == second.Call.Id ? Finish.Delta : Finish.ResumeDelta);
        return true;
    }

    // Prove the consumer total using a bound or the settled prerequisite
    // before starting its strict sibling. Keep the real seed and all
    // spending tests. A failed proof merely defers the sibling.
    private sealed record Continuation(PairSite Consumer, int Sibling, int Ceiling, Ratio Left, int Count,
        int Condition, int Minimum);

    // Identify the arm demanded with enough remaining capacity. Only
    // follow verified copies back to the same ceiling and consumer.
    // RequiredReduction still has to prove the arm is an isolated reduction.
    private static (int Arm, int Condition, int Minimum) RemainingArm(Plan root, Activity select,
        Activity consumer, int ceiling, ReadOnlySpan<Ratio> parent)
    {
        Activity Get(int id) => root.Steps[id - 1].Activity;
        bool Available(Activity a) => Plain(a) || a.Guards.AsSpan().SequenceEqual(consumer.Guards.AsSpan());
        int Source(int id)
        {
            while (Get(id).Name == "Copy" && Available(Get(id))) id = Get(id).Inputs[0];
            return id;
        }
        if (!Available(select)) return default;
        int condition = select.Inputs[0];
        var test = Get(condition);
        bool invert = false;
        while (test.Name is "Copy" or "Truth" or "Flag" or "Not")
        {
            if (!Available(test)) return default;
            invert ^= test.Name == "Not";
            test = Get(test.Inputs[0]);
        }
        if (!Available(test) || test.Inputs is not [int x, int y]) return default;
        // Normalize to x < y, preserving the truth polarity of the
        // original selector. The first form needs one spare unit.
        if (test.Name is not ("Less" or "AtLeast" or "Greater" or "AtMost")) return default;
        if (test.Name is "Greater" or "AtMost") (x, y) = (y, x);
        invert ^= test.Name is "AtLeast" or "AtMost";
        x = Source(x);
        y = Source(y);
        if (x == consumer.Id && y == ceiling) return Arm(!invert, 1);

        // For ceiling - result >= threshold the normalized test must
        // be false. Never evaluate the subtraction or a computed threshold
        // during admission. FinishSibling will demand the real condition.
        var difference = Get(x);
        var threshold = Get(y);
        if (!Available(difference) || difference.Name != "Sub" ||
            Source(difference.Inputs[0]) != ceiling || Source(difference.Inputs[1]) != consumer.Id ||
            !Available(threshold) || threshold.Type != "int") return default;
        // This direction needs only an upper bound. ParentFacts has already
        // followed known input choices and checked each intermediate. Never
        // treat a magnitude as an exact value for a choice or a divisor.
        // Keep fractional scales unknown here rather than rounding a rate.
        var bound = parent[y];
        if (bound.ExactValue is int n) return Arm(invert, n);
        return bound is { D: 1, N: <= int.MaxValue } ? Arm(invert, (int)bound.N) : default;

        (int, int, int) Arm(bool take, int minimum) =>
            (select.Inputs[take ? 1 : 2], take ? condition : -condition, minimum);
    }

    // RequiredReduction proved that the tally reads only independent
    // projections, literals and their forwarding copies. Bound all its
    // prefixes before using the result in a second, separate proof.
    private static bool CanStartEarly(Plan root, object[] fields, Split split, PairSite tally,
        Continuation next, PairEvidence evidence)
    {
        Span<Bound> parent = stackalloc Bound[tally.Call.Id];
        parent.Clear();
        Activity Leaf(int id)
        {
            var a = root.Steps[id - 1].Activity;
            while (a.Name == "Copy") a = root.Steps[a.Inputs[0] - 1].Activity;
            return a;
        }
        foreach (int input in tally.Call.Inputs.AsSpan()[1..])
        {
            var a = Leaf(input);
            if (a.Type != "int") return false;
            parent[input] = Bound.Leaf(a.Form == Form.Constant ? a.Literal!.Value : (int)Project(a, fields));
        }
        int count = ((byte[])Project(Leaf(tally.Call.Inputs[0]), fields)).Length;
        if (!Total(tally.Step, tally.Call, count, parent, out long upper)) return false;
        evidence.TallyBound = upper;
        bool eligible = CanOverlap(root, fields, split, next, new Ratio(upper), evidence);
        evidence.EntryBound = evidence.ContinuationBound;
        return eligible;
    }

    private static bool CanOverlap(Plan root, object[] fields, Split split, Continuation next,
        Ratio tally, PairEvidence evidence, int? settled = null)
    {
        Span<Ratio> parent = stackalloc Ratio[root.Steps.Length + 1];
        Span<int> origin = stackalloc int[parent.Length];
        ParentFacts(root, fields, split.ZeroSlot, parent, origin, split.Partner, tally);
        if (!Magnitude(next.Consumer, next.Ceiling, origin, parent, out var right)) return false;
        int source = origin[next.Consumer.Call.Inputs[0]];
        int length = ((byte[])Project(root.Steps[source - 1].Activity, fields)).Length;
        // At handoff the real incoming subtotal can replace the entire
        // producer estimate. Keep its absolute value for signed headroom.
        var bound = next.Condition != 0 && settled is int seed
            ? Ratio.Sum(Ratio.Leaf(seed), right, 1, length)
            : Ratio.Sum(next.Left, right, next.Count, length);
        int limit = (int)Project(root.Steps[next.Ceiling - 1].Activity, fields);
        evidence.ContinuationBound = bound;
        if (next.Condition != 0) return bound.Fits(limit, next.Minimum);
        // Here the real seed and all state comparisons remain intact. A
        // normal break still reaches the strict sibling. Every prefix
        // must fit, including limit - state for a negative subtotal.
        return bound.Denominator > 0 &&
            bound.Numerator <= (Int128)bound.Denominator * (int.MaxValue - limit);
    }

    private static bool StrictSuffix(Plan root, Activity tail, Activity consumer, int intervening,
        ReadOnlySpan<int> origin)
    {
        if (tail.Id == consumer.Id) return intervening == 0;
        Activity Get(int id) => root.Steps[id - 1].Activity;
        // Verify the whole remaining DAG once, including right operands.
        // Independent cursors may fail, but only after the pair. They must
        // take their source, seed and captures directly from input or literals.
        Span<bool> needed = stackalloc bool[tail.Id + 1];
        needed.Clear();
        needed[tail.Id] = true;
        for (int i = tail.Id; i > 0; i--)
        {
            if (!needed[i] || i == consumer.Id) continue;
            var a = Get(i);
            if (!Plain(a) && !a.Guards.AsSpan().SequenceEqual(consumer.Guards.AsSpan())) return false;
            if (origin[i] != 0 || a.Form == Form.Constant) continue;
            if (a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal))
            {
                if (a.Id <= consumer.Inputs[1] || a.Id >= consumer.Id || --intervening < 0) return false;
                foreach (int id in a.Inputs)
                    if (origin[id] == 0 && Get(id).Form != Form.Constant) return false;
            }
            else if (Arithmetic(a) || a.Name == "Copy")
            {
                // A parent calculation already captured by the consumer
                // must not be rerun when the producer frame resumes.
                if (i < consumer.Id) return false;
                foreach (int id in a.Inputs) needed[id] = true;
            }
            else return false;
        }
        return intervening == 0;
    }

    // Default is unknown. Only a literal or a validated input projection
    // retains its signed value through captures and copies. A magnitude
    // bound alone cannot provide an exact comparison operand or divisor.
    private readonly record struct Ratio(long N, long D = 1, int? ExactValue = null)
    {
        internal bool Known => D != 0;
        internal static Ratio Leaf(int n) => new(Math.Abs((long)n), 1, n);

        // A leaf can represent MinValue. Each computed result must first
        // fit the symmetric Int32 range, before any subsequent discount.
        // Keep at most 2^31 units of scale. Hence N <= 2^62 and even the
        // product of two numerators fits Int128. Decline on larger scales.
        private static Ratio Result(Int128 n, long d) =>
            d > 0 && d <= (1L << 31) && n <= d * int.MaxValue ? new((long)n, d) : default;

        internal static Ratio Maximum(Ratio x, Ratio y)
        {
            if (!x.Known || !y.Known) return default;
            var larger = (Int128)x.N * y.D > (Int128)y.N * x.D ? x : y;
            return larger with { ExactValue = null };
        }

        // Each numerator times a length and the opposite scale is below
        // 2^124. Equal denominators can be kept as-is, even for large inputs.
        internal static DeltaLimit Sum(Ratio x, Ratio y, int left = 1, int right = 1)
        {
            Int128 a = (Int128)x.N * left, b = (Int128)y.N * right;
            return x.D == y.D ? new(a + b, x.D) : new(a * y.D + b * x.D, x.D * y.D);
        }

        internal static Ratio Transfer(Activity a, OperandBounds values)
        {
            if (a.Name is "Flag" or "Less") return new(1);
            var ids = a.Inputs;
            if (a.Form == Form.Select) return Maximum(values[ids[1]], values[ids[2]]);
            var x = values[ids[0]];
            if (a.Name == "Copy") return x;
            var y = values[ids[1]];
            if (!x.Known || !y.Known) return default;
            if (a.Name is "Add" or "Sub")
            {
                var sum = Sum(x, y);
                return Result(sum.Numerator, sum.Denominator);
            }
            return a.Name switch
            {
                "Mul" => Result((Int128)x.N * y.N, x.D * y.D),
                "Div" when y.ExactValue.HasValue && y.N != 0 => Result(x.N, x.D * y.N),
                _ => default
            };
        }
    }

    // A refinement belongs to one consumer. In particular it cannot
    // flow backwards into a price already demanded by an earlier test.
    private readonly ref struct OperandBounds(ReadOnlySpan<Ratio> values, int item = 0, int upper = byte.MaxValue)
    {
        private readonly ReadOnlySpan<Ratio> source = values;
        internal Ratio this[int id] => id == item ? new(upper) : source[id];
    }

    // For each possible truth of a slot, bound the current byte if that
    // outcome is reached. -1 excludes an impossible arm. All inputs refer
    // to earlier slots, so one forward pass also handles shared subgraphs.
    private readonly record struct ItemFacts(int Nonzero, int Zero)
    {
        internal static ItemFacts Unknown => new(byte.MaxValue, byte.MaxValue);

        internal static ItemFacts Derive(Plan step, Activity a, int item, ReadOnlySpan<Ratio> values,
            ReadOnlySpan<ItemFacts> facts)
        {
            var ids = a.Inputs;
            if (a is { Form: Form.Constant, Type: "int", Literal: int n })
                return n == 0 ? new(-1, byte.MaxValue) : new(byte.MaxValue, -1);
            if (a.Form == Form.Select)
            {
                var condition = facts[ids[0]];
                var yes = facts[ids[1]];
                var no = facts[ids[2]];
                // Short-circuit logic returns the tested Boolean itself
                // on one arm. Only identity proves the contrary outcome
                // impossible, even when the two tests have equal bounds.
                var selector = step.Steps[ids[0] - 1].Activity;
                int tested = selector.Name == "Flag" ? selector.Inputs[0] : selector.Id;
                if (ids[1] == tested) yes = yes with { Zero = -1 };
                if (ids[2] == tested) no = no with { Nonzero = -1 };

                // Each path requires both its condition and its result.
                // Either path may produce the requested result.
                int Join(int thenBound, int elseBound) =>
                    Math.Max(Math.Min(condition.Nonzero, thenBound), Math.Min(condition.Zero, elseBound));
                return new(Join(yes.Nonzero, no.Nonzero), Join(yes.Zero, no.Zero));
            }
            if (a.Name is "Flag" or "Truth" or "Copy") return facts[ids[0]];
            if (a.Name == "Not") return new(facts[ids[0]].Zero, facts[ids[0]].Nonzero);
            if (ids is not [int x, int y] || x != item && y != item) return Unknown;
            bool left = x == item;
            if (values[left ? y : x].ExactValue is not int k) return Unknown;

            // Keep the full range for impossible negative cutoffs. The
            // magnitude of a signed input is not its comparison threshold.
            int inclusive = k >= 0 ? Math.Min(k, byte.MaxValue) : byte.MaxValue;
            int strict = k > 0 ? Math.Min(k - 1, byte.MaxValue) : byte.MaxValue;
            return (a.Name, left) switch
            {
                ("Greater", true) or ("Less", false) => new(byte.MaxValue, inclusive),
                ("AtMost", true) or ("AtLeast", false) => new(inclusive, byte.MaxValue),
                ("Less", true) or ("Greater", false) => new(strict, byte.MaxValue),
                ("AtLeast", true) or ("AtMost", false) => new(byte.MaxValue, strict),
                _ => Unknown
            };
        }

        // Plan validation guarantees guard dominance at this use. Never
        // propagate a later condition backwards into an earlier operand.
        internal static int Upper(Activity use, int item, ReadOnlySpan<ItemFacts> facts)
        {
            int upper = byte.MaxValue;
            if (use.Inputs.Contains(item))
                foreach (int guard in use.Guards)
                {
                    var fact = facts[Math.Abs(guard)];
                    upper = Math.Min(upper, guard > 0 ? fact.Nonzero : fact.Zero);
                }
            return upper < 0 ? byte.MaxValue : upper;
        }
    }

    // ReductionStep proved every selected next state is unchanged or a
    // single update of the original state. Strengthen that proof here:
    // each predicate reading state must stay false in both coordinate
    // systems. Other guards and stop/continue decisions are unaffected.
    private static bool Magnitude(PairSite site, int ceiling, ReadOnlySpan<int> origin,
        ReadOnlySpan<Ratio> parent, out Ratio delta)
    {
        delta = new(0);
        var inputs = site.Call.Inputs;
        if (origin[inputs[0]] == 0) return false;
        Span<Ratio> values = stackalloc Ratio[site.Step.Steps.Length + 1];
        Span<bool> limit = stackalloc bool[values.Length];
        Span<ItemFacts> facts = stackalloc ItemFacts[values.Length];
        facts.Fill(ItemFacts.Unknown);
        values.Clear();
        limit.Clear();
        // The verified byte-step signature is state, item, captures.
        int item = site.Step.Steps[1].Activity.Id;
        values[1] = new(0); // change relative to the incoming state
        foreach (var row in site.Step.Steps)
        {
            var a = row.Activity;
            int id = a.Id;
            if (id == 1 || id == site.Step.Result) continue;
            var ids = a.Inputs;
            if (a.Form == Form.Argument)
            {
                values[id] = id == item ? new(byte.MaxValue) : parent[inputs[id - 1]];
                limit[id] = id > 2 && origin[inputs[id - 1]] == ceiling;
                if (!values[id].Known) return false;
                continue;
            }
            facts[id] = ItemFacts.Derive(site.Step, a, item, values, facts);
            if (a.Name == "Copy") limit[id] = limit[ids[0]];
            if (SubtractsState(a))
            {
                if (!limit[ids[0]]) return false;
                continue;
            }

            var operands = new OperandBounds(values, item, ItemFacts.Upper(a, item, facts));
            // The only uses allowed for a difference by ReductionStep
            // are comparisons. Check every one, including dormant arms.
            foreach (int operand in ids)
            {
                if (!SubtractsState(site.Step.Steps[operand - 1].Activity)) continue;
                if (a.Name != "Greater" || ids[1] != operand || !operands[ids[0]].Known) return false;
                delta = Ratio.Maximum(delta, operands[ids[0]]);
            }
            if (ids.Contains(1) && a.Form != Form.Select)
            {
                if (a.Name == "AtLeast" && ids[0] == 1 && limit[ids[1]]) continue;
                if (a.Name != "Add" || ids[0] != 1) return false;
            }
            if (a.Type != "int") continue;
            values[id] = a.Form == Form.Constant ? Ratio.Leaf(a.Literal!.Value) : Ratio.Transfer(a, operands);
            if (!values[id].Known) return false;
            if (a.Name == "Add" && ids[0] == 1)
                delta = Ratio.Maximum(delta, values[id]);
        }
        return true;
    }
}
