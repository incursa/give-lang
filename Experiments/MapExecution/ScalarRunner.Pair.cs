// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

// One-shot internal observation, separate from the user's ordered cursor
// observer. Tests can rendezvous inside the actual evaluators.
internal sealed class PairEvidence(Action<int, IterationEvent>? checkpoint = null)
{
    internal LoopMeasurement[] Lanes { get; private set; } = [new(false), new(false)];
    internal void Prepare(int workers, int slots)
    {
        if (workers == 3) Lanes = [.. Lanes, new(false)];
        foreach (var lane in Lanes) lane.Parent = new(slots + 1);
    }
    // Test-only checkpoint after publication, outside the user observer.
    internal Action<int>? Settled { get; init; }
    internal long? TallyBound { get; set; }
    internal bool EarlyEligible { get; set; }
    internal bool EarlyStarted { get; set; }
    internal (int Producer, int Consumer)? StateEdge { get; set; }
    // Per-item bounds and weighted total, even for a tight budget.
    internal (DeltaLimit Left, DeltaLimit Right, DeltaLimit Total)? Candidate { get; set; }
    // The first decision bounds only the producer. The second can use
    // the completed prerequisite. Eligibility alone does not imply that
    // a spare worker was available or that the two visits overlapped.
    internal (int Prerequisite, DeltaLimit ProducerBound)? Fork { get; set; }
    internal DeltaLimit? EntryBound { get; set; }
    internal DeltaLimit? ContinuationBound { get; set; }
    internal int? EligibleSibling { get; set; }
    internal DeltaLimit? DeltaBound { get; set; }
    internal string? InlineReason { get; set; }
    internal IterationOptions? Observe(int index) =>
        checkpoint == null ? null : new(observe: e => checkpoint(index, e));
}

public static partial class ScalarRunner
{
    // Opt-in experiment. The caller supplies one plan and one request. No
    // public entry point, saved model, ordinary runner or trace opts into it.
    internal static object RunPairChecked(ScalarPlan program, object input, int workers, PairEvidence evidence,
        CancellationToken stop = default, IterationOptions? options = null)
    {
        if (workers is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(workers));
        stop.ThrowIfCancellationRequested();
        var snapshot = Argument(program, input);
        evidence.Prepare(workers, program.Body.Steps.Length);
        stop.ThrowIfCancellationRequested();
        object Inline(string reason, IterationSession? session = null)
        {
            evidence.InlineReason = reason;
            session ??= new IterationSession(stop, options) { Loops = evidence.Lanes[0] };
            session.Check();
            return PublishValue(program, Execute(program, program.Body, snapshot, 0, null, session: session));
        }

        if (options != null) return Inline("ordered observation or quota");
        var root = program.Body;
        var join = root.Steps[root.Result - 1].Activity;
        PairSite Site(Activity call) => new(call, program.Functions[Iteration.StepName(call.Name)!]);
        if (!Independent(program, join))
        {
            if (!Carried(program, out int producer, out int consumer, out int intervening))
                return Inline("unsupported dependencies or control");

            // Try to overlap a mandatory prerequisite with the producer,
            // or prove the consumer independent of the incoming subtotal.
            evidence.StateEdge = (producer, consumer);
            var before = Site(root.Steps[producer - 1].Activity);
            var after = Site(root.Steps[consumer - 1].Activity);
            if (workers >= 2 && TrySplit(root, before, after, intervening, (object[])snapshot!, evidence, out var split))
            {
                var partner = split.Partner == consumer ? after : Site(root.Steps[split.Partner - 1].Activity);
                MatchExpressions(program, before, partner);
                return EvaluatePair(program, snapshot!, before, partner, workers, evidence, stop, split);
            }
            if (intervening != 0) return Inline("unproven intervening work");
            MatchExpressions(program, before, after);
            return Inline($"loop #{consumer} starts from loop #{producer}",
                new PairSession(before, stop, evidence.Observe(0), after) { Loops = evidence.Lanes[0] });
        }

        // Admission has no evaluator frames. It inspects the validated
        // snapshot and plan metadata only, never demanding a capture.
        var first = Site(root.Steps[join.Inputs[0] - 1].Activity);
        var second = Site(root.Steps[join.Inputs[1] - 1].Activity);
        var fields = (object[])snapshot!;
        int Length(Activity call) => ((byte[])Project(root.Steps[call.Inputs[0] - 1].Activity, fields)).Length;
        int count = Length(first.Call);
        if (count == 0) return Inline("empty left input");
        Span<Bound> parent = stackalloc Bound[root.Steps.Length + 1];
        if (!ParentBounds(root, join, fields, parent)) return Inline("uncertain parent arithmetic");
        if (!Total(first.Step, first.Call, count, parent, out _)) return Inline("first loop may fail");
        if (Length(second.Call) == 0) return Inline("empty right input");

        MatchExpressions(program, first, second);
        return EvaluatePair(program, snapshot!, first, second, workers, evidence, stop, default);
    }

    private readonly record struct Settlement(object? Value, ExceptionDispatchInfo? Fault)
    {
        internal object Get()
        {
            Fault?.Throw();
            return Value ?? throw new InvalidOperationException("Unsettled loop.");
        }
    }

    private enum Finish { Join, Delta, ResumeDelta, ResumePrerequisite }
    private readonly record struct Split(int Partner, int ZeroSlot, Finish Then, Continuation? Next = null);

    // Keep value faults as data until every admitted participant
    // drains. An early sibling fault cannot stop a mandatory consumer.
    private static Settlement EvaluateBranch(LoopScope branch, int slot, int zeroSlot = 0)
    {
        try
        {
            return new(zeroSlot == 0 ? branch.Demand(slot) : branch.DemandWithZero(slot, zeroSlot), null);
        }
        catch (Exception e) when (!branch.Session.IsObserverFault(e) && Classify(e) != null)
        {
            return new(null, ExceptionDispatchInfo.Capture(e));
        }
    }

    // The bound admits work only. Demand the original condition once
    // with the settled consumer, even before delivering a sibling fault.
    private static void FinishSibling(LoopScope frame, Continuation next, Settlement sibling)
    {
        if (next.Condition != 0 &&
            ((int)frame.Demand(Math.Abs(next.Condition)) != 0) != (next.Condition > 0))
            throw new InvalidOperationException("Conditional loop admission disagreed with its guard.");
        frame.Supply(next.Sibling, (int)sibling.Get());
    }

    // The last prerequisite owns the continuation when a distinct
    // third worker has claimed the independent sibling. The final map
    // join is for draining and delivering results, not for readiness.
    private static (object Left, object Right, bool Finished) RunReady(ScalarPlan program, object snapshot,
        int producer, LoopScope[] branches, Split split, Continuation early, PairEvidence evidence,
        CancellationToken stop)
    {
        evidence.EarlyEligible = true;
        evidence.EligibleSibling = early.Sibling;
        var report = new LoopScope(program, snapshot, null, null,
            new IterationSession(stop, evidence.Observe(2)) { Loops = evidence.Lanes[2] });
        var prerequisites = new Settlement[2];
        Settlement consumer = default, sibling = default;
        // Low bits count settled prerequisites. The report can claim
        // the high bit only before either finishes. With fewer than
        // two helpers the caller or a recycled lane always loses this
        // claim, so it never blocks progress by starting the report.
        const int started = 4;
        int state = 0;
        bool Work(int i)
        {
            if (i == 2)
            {
                if (Interlocked.CompareExchange(ref state, started, 0) != 0) return false;
                evidence.EarlyStarted = true;
                sibling = EvaluateBranch(report, early.Sibling, split.ZeroSlot);
                evidence.Settled?.Invoke(i);
                return true;
            }
            prerequisites[i] = i == 0 ? EvaluateBranch(branches[0], producer) :
                EvaluateBranch(branches[1], split.Partner, split.ZeroSlot);

            // Publish both results and transfer exclusive use of the
            // producer frame to the last finisher, on either thread.
            int published = Interlocked.Increment(ref state);
            evidence.Settled?.Invoke(i);
            if (published == started + 2 &&
                prerequisites[0].Fault == null && prerequisites[1].Fault == null)
            {
                branches[0].Supply(split.Partner, (int)prerequisites[1].Value!);
                consumer = EvaluateBranch(branches[0], early.Consumer.Call.Id);
            }
            return true;
        }
        var ran = CollectionExecution.Map(new[] { 0, 1, 2 }, Work, 3, stop);
        var left = prerequisites[0].Get();
        var right = prerequisites[1].Get();
        if (ran[2])
        {
            consumer.Get();
            FinishSibling(branches[0], early, sibling);
        }
        return (left, right, ran[2]);
    }

    // A plain join needs no assumptions. Only the private second frame
    // uses a proved zero guard or the translated zero-based seed.
    private static object EvaluatePair(ScalarPlan program, object snapshot, PairSite first, PairSite second,
        int workers, PairEvidence evidence, CancellationToken stop, Split split)
    {
        var parents = MatchParents(program.Body, first, second);
        PairSession Session(PairSite site, int lane) => new(site, stop, evidence.Observe(lane))
            { Loops = evidence.Lanes[lane], Parents = parents };
        // A shared input snapshot and initially empty result cells. No
        // execution state or exception is copied between parent frames.
        LoopScope[] branches = [new(program, snapshot, null, null, Session(first, 0)),
            new(program, snapshot, null, null, Session(second, 1))];

        (object Left, Settlement Right) RunTwo(int left, int right, int zeroSlot = 0)
        {
            var results = CollectionExecution.Map(new[] { 0, 1 }, i =>
                i == 0 ? EvaluateBranch(branches[0], left) : EvaluateBranch(branches[1], right, zeroSlot), workers, stop);
            return (results[0].Get(), results[1]);
        }

        var root = program.Body;
        object left, right;
        if (workers == 3 && split.Next is { } early &&
            CanStartEarly(root, (object[])snapshot, split, second, early, evidence))
        {
            var ready = RunReady(program, snapshot, first.Call.Id, branches, split, early, evidence, stop);
            if (ready.Finished) return branches[0].Demand(root.Result);
            (left, right) = (ready.Left, ready.Right);
            // A late or busy helper leaves the original two-worker
            // continuation intact, with both prerequisite results ready.
        }
        else
        {
            var pair = RunTwo(first.Call.Id, second.Call.Id, split.ZeroSlot);
            (left, right) = (pair.Left, pair.Right.Get());
        }
        if (split.Then == Finish.Join)
            return Primitive(root.Steps[root.Result - 1].Activity, left, right, null, null);

        int value = (int)right;
        if (split.Then != Finish.ResumePrerequisite)
            value = checked((int)left + value);
        if (split.Then == Finish.Delta) return value;
        branches[0].Supply(second.Call.Id, value);

        // The consumer needs only these two results. If its success is
        // proved, the strict sibling can start alongside it in the same
        // private second frame, which retains the discharged guard.
        if (split.Next is { } next &&
            CanOverlap(root, (object[])snapshot, split, next, Ratio.Leaf(value), evidence, (int)left))
        {
            evidence.EligibleSibling = next.Sibling;
            var completed = RunTwo(next.Consumer.Call.Id, next.Sibling);
            FinishSibling(branches[0], next, completed.Right);
        }
        return branches[0].Demand(root.Result);
    }

    private static bool PairInput(ScalarPlan program) =>
        program.InputLayout is { Nested: false } layout &&
        layout.Leaves.All(t => t is "int" or "bytes") && !program.UsesBlocks && !program.HasFoldSteps;

    // Verified byte loops take their initial state as operand two. Do
    // not infer a handoff from shared input fields or equal runtime values.
    private static bool Carried(ScalarPlan program, out int producer, out int consumer, out int intervening)
    {
        producer = consumer = intervening = 0;
        if (!PairInput(program)) return false;
        foreach (var row in program.Body.Steps)
        {
            var a = row.Activity;
            if (a.Effect != Effect.Pure || !a.After.IsEmpty) return false;
            if (!a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal)) continue;
            if (consumer != 0 || !ReductionStep(program.Functions[Iteration.StepName(a.Name)!])) return false;
            if (producer == 0) producer = a.Id;
            else if (a.Inputs[1] == producer) consumer = a.Id;
            else intervening++;
        }
        return consumer != 0;
    }

    private static bool Independent(ScalarPlan program, Activity join)
    {
        if (!PairInput(program) ||
            join is not { Form: Form.Apply, Name: "Add" or "Sub", Type: "int", Inputs: [_, _] } ||
            join.Inputs[0] == join.Inputs[1]) return false;
        var root = program.Body;
        Activity Get(int id) => root.Steps[id - 1].Activity;
        foreach (var row in root.Steps)
        {
            var a = row.Activity;
            if (!Plain(a)) return false;
            if (a.Id == join.Id) continue;
            if (join.Inputs.Contains(a.Id))
            {
                if (!a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal) ||
                    !Projection(Get(a.Inputs[0])) || !ReductionStep(program.Functions[Iteration.StepName(a.Name)!])) return false;
                foreach (int id in a.Inputs)
                    if (join.Inputs.Contains(id) || Get(id).Type is not ("bytes" or "int")) return false;
            }
            else if (Arithmetic(a) || a is { Name: "Copy", Type: "int" })
            {
                // Exclude even indirect dependencies on either loop. Every
                // edge in a parent chain must lead back to plain leaves.
                if (a.Inputs.Any(id => id == join.Id || join.Inputs.Contains(id))) return false;
            }
            else if (!(a.Form == Form.Argument || a.Form == Form.Constant && a.Type == "int" ||
                Projection(a))) return false;
        }
        return true;
    }

    private static bool Plain(Activity a) => a.Effect == Effect.Pure && a.Guards.IsEmpty && a.After.IsEmpty;

    private static bool Arithmetic(Activity a) => a is
        { Form: Form.Apply, Type: "int", Name: "Add" or "Sub" or "Mul" or "Div" };

    private static bool Projection(Activity a) =>
        a.Name.StartsWith("Field.", StringComparison.Ordinal) && a.Inputs is [1];

    private static object Project(Activity a, object[] fields) =>
        fields[int.Parse(a.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture)];

    private enum ReductionValue { Term, Subtotal, Difference }

    // In a verified scalar step the first parameter is the incoming state.
    private static bool SubtractsState(Activity a) => a is { Name: "Sub", Inputs: [_, 1] };

    private static bool ReductionStep(Plan body)
    {
        // Distinguish an update to the subtotal from a checked difference
        // consumed only by a comparison. Neither is an independent term.
        Span<ReductionValue> kind = stackalloc ReductionValue[body.Steps.Length + 1];
        kind.Clear();
        kind[1] = ReductionValue.Subtotal;
        foreach (var row in body.Steps)
        {
            var a = row.Activity;
            if (a.Effect != Effect.Pure || !a.After.IsEmpty) return false;
            foreach (int g in a.Guards)
                if (kind[Math.Abs(g)] != ReductionValue.Term) return false;
            var ids = a.Inputs;
            if (a.Id == body.Result)
                return a.Name == "IterationResult" && kind[ids[1]] == ReductionValue.Subtotal;
            if (a.Type is not ("int" or "bool")) return false;
            if (a.Form is Form.Argument or Form.Constant) continue;
            if (a.Form == Form.Select)
            {
                if (kind[ids[0]] != ReductionValue.Term || kind[ids[1]] != kind[ids[2]] ||
                    kind[ids[1]] == ReductionValue.Difference) return false;
                kind[a.Id] = kind[ids[1]];
                continue;
            }
            if (a.Name is "Add" or "Sub" && ids[0] == 1 && kind[ids[1]] == ReductionValue.Term)
            {
                kind[a.Id] = ReductionValue.Subtotal;
                continue;
            }
            if (SubtractsState(a) && kind[ids[0]] == ReductionValue.Term)
            {
                kind[a.Id] = ReductionValue.Difference;
                continue;
            }
            // Only the original state and separately bounded differences
            // can be compared. A derived subtotal could overflow before the
            // branch selecting the next state.
            bool comparison = a.Name is "Same" or "Different" or "Less" or "Greater" or "AtMost" or "AtLeast";
            foreach (int id in ids)
                if (kind[id] != ReductionValue.Term &&
                    !(comparison && (id == 1 || kind[id] == ReductionValue.Difference))) return false;
            if (!comparison && !Arithmetic(a) && a.Name is not ("Copy" or "Truth" or "Flag" or "Not")) return false;
        }
        return false;
    }

    // Unknown is the default. Never use arithmetic on two actual captures
    // to obtain a fact. Even a known nonzero denominator gives us only the
    // numerator's magnitude bound. Reject MinValue to exclude MinValue / -1.
    private readonly record struct Bound(long? Max, bool Nonzero = false)
    {
        internal static Bound Leaf(int n) => new(Math.Abs((long)n), n != 0);
        internal bool Fits => Max is <= int.MaxValue;

        internal static Bound Transfer(Activity a, ReadOnlySpan<Bound> bounds)
        {
            // Less produces an integer flag directly. Other comparisons
            // produce a Boolean converted by Flag before use as a guard.
            if (a.Name is "Flag" or "Less") return new(1);
            if (a.Form == Form.Select)
            {
                var left = bounds[a.Inputs[1]];
                var right = bounds[a.Inputs[2]];
                return left.Max is long l && right.Max is long r
                    ? new(Math.Max(l, r), left.Nonzero && right.Nonzero) : default;
            }
            var x = bounds[a.Inputs[0]];
            if (a.Name == "Copy") return x;
            var y = bounds[a.Inputs[1]];
            if (!x.Fits || !y.Fits) return default;
            // Each operand is bounded by Int32.MaxValue. The intermediate
            // sums and products therefore fit Int64.
            return a.Name switch
            {
                "Add" or "Sub" => new(x.Max + y.Max),
                "Mul" => new(x.Max * y.Max),
                "Div" when y.Nonzero => new(x.Max),
                _ => default
            };
        }
    }

    private static bool ParentBounds(Plan root, Activity join, object[] fields, Span<Bound> bounds)
    {
        bounds.Clear();
        foreach (var row in root.Steps)
        {
            var a = row.Activity;
            if (a.Type != "int" || a.Id == join.Id || join.Inputs.Contains(a.Id)) continue;
            bounds[a.Id] = a.Form == Form.Constant ? Bound.Leaf(a.Literal!.Value) :
                Projection(a) ? Bound.Leaf((int)Project(a, fields)) : Bound.Transfer(a, bounds);
            // A raw right-only leaf may be Int32.MinValue. Reject that
            // magnitude when used in a calculation or the left proof.
            if (Arithmetic(a) && !bounds[a.Id].Fits) return false;
        }
        return true;
    }

    // A strict join can still skip its right input when its left fails.
    // Bound |state| by |seed| + count * max(|increment|) for every prefix.
    private static bool Total(Plan body, Activity call, int count, ReadOnlySpan<Bound> parent, out long upper)
    {
        upper = 0;
        var seed = parent[call.Inputs[1]];
        int next = body.Steps[body.Result - 1].Activity.Inputs[1];
        Span<Bound> bounds = stackalloc Bound[body.Steps.Length + 1];
        bounds.Clear();
        // ReductionStep separated subtotal slots from independent terms.
        // For subtotal slots bound the change relative to the incoming
        // state. Keeping it changes it by zero. Include both arms and all
        // potential visits, even if an earlier exit could shorten the loop.
        bounds[1] = new(0);
        long largestMinuend = 0;
        foreach (var row in body.Steps)
        {
            var a = row.Activity;
            int id = a.Id;
            if (id == 1 || a.Type != "int") continue;
            if (SubtractsState(a))
            {
                // State has delta zero, not value zero. Defer this check
                // until the maximum incoming subtotal is known. Comparisons
                // need no numeric bound on their operands to bound the flag.
                if (bounds[a.Inputs[0]].Max is not long magnitude) return false;
                largestMinuend = Math.Max(largestMinuend, magnitude);
                continue;
            }
            bounds[id] = a.Form switch
            {
                Form.Argument when id == 2 => new(byte.MaxValue),
                Form.Argument => parent[call.Inputs[id - 1]],
                Form.Constant => Bound.Leaf(a.Literal!.Value),
                _ => Bound.Transfer(a, bounds)
            };
            if (!bounds[id].Fits) return false;
        }
        // Before a visit there have been at most count - 1 updates.
        // Allow either sign, including a negative subtotal. No branch
        // condition promises a cap or guarantees that a loop exits early.
        long? incoming = seed.Max + (count - 1) * bounds[next].Max;
        if (incoming + bounds[next].Max is not long total || total > int.MaxValue ||
            incoming + largestMinuend > int.MaxValue) return false;
        upper = total;
        return true;
    }
}
