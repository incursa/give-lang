// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    internal enum Body { IntegerStack, IntegerRegions, GetterFrame, AsyncFrame, AsyncSequence, AsyncIndependent }
    internal sealed record BodyDecision(Body Strategy, string Reason, int? BlockingSlot = null, bool InlineHint = false)
    {
        public ImmutableArray<int> SharedSlots { get; init; } = [];
        public int? IndependentSlot { get; init; }
    }

    // This selects the actual scalar exporter, independently of CPU scheduling.
    // The input is a verified library plan, including every dormant operation.
    internal static BodyDecision ChooseBody(Plan plan) => ChooseBody(plan, plan.ReachableSlots());

    private static BodyDecision ChooseBody(Plan plan, ImmutableArray<int> reachable)
    {
        // Even a dormant read changes the public task and cancellation ABI.
        foreach (var step in plan.Steps)
            if (step.Activity.Effect != Effect.Pure)
                return ChooseAsync(plan, reachable);
        foreach (int id in reachable)
            if (plan.Steps[id - 1].Activity.Name.StartsWith("host.", StringComparison.Ordinal))
                return new(Body.GetterFrame, "pure-callback", id);

        bool conditional = false;
        foreach (int id in reachable)
        {
            var a = plan.Steps[id - 1].Activity;
            if (a.Type != "int") return new(Body.GetterFrame, "non-integer", a.Id);
            if (!a.After.IsEmpty) return new(Body.GetterFrame, "serial-prerequisite", a.Id);
            if (a.Name is "Div" or "Mod") return new(Body.GetterFrame, "partial-arithmetic", a.Id);
            if (a.Name is not ("Parameter" or "Const" or "Copy" or "Add" or "Sub" or "Mul" or "Less" or "Select"))
                return new(Body.GetterFrame, "unsupported-operation", a.Id);
            if (a.Form == Form.Select) conditional = true;
        }

        if (FitsInteger(plan, reachable.Length)) return new(Body.IntegerStack, "compact-expression", InlineHint: true);
        if (!conditional) return new(Body.IntegerStack, "straight-line");
        var shared = SharedAcrossBranches(plan);
        return shared.IsEmpty ? new(Body.IntegerStack, "conditional-dag")
            : new(Body.IntegerRegions, "cross-branch-sharing") { SharedSlots = shared };
    }

    internal sealed record BodyDescription(Body Strategy, string Reason, int? BlockingSlot, bool InlineHint,
        int Slots, string ExpandedOccurrences, IEnumerable<int> Unreachable,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<int> SharedSlots,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AsyncDescription? Async)
    {
        // Disambiguate the saved-slot calculation in old and current inspections.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SequenceLayout => Strategy == Body.AsyncSequence ? "guard-runs" : null;
    }

    internal static BodyDescription DescribeBody(Plan plan)
    {
        var reachable = plan.ReachableSlots();
        var choice = ChooseBody(plan, reachable);
        // Count the result expression without expanding the DAG. A decimal
        // string keeps even the deepest diamond exact in JavaScript.
        var sizes = new BigInteger[plan.Steps.Length + 1];
        foreach (var step in plan.Steps)
        {
            BigInteger count = 1;
            foreach (int input in step.Activity.Inputs) count += sizes[input];
            sizes[step.Activity.Id] = count;
        }
        return new(choice.Strategy, choice.Reason, choice.BlockingSlot, choice.InlineHint, plan.Steps.Length,
            sizes[plan.Result].ToString(CultureInfo.InvariantCulture),
            Enumerable.Range(1, plan.Steps.Length).Except(reachable),
            choice.SharedSlots.IsEmpty ? default : choice.SharedSlots,
            choice.Strategy is Body.AsyncFrame or Body.AsyncSequence or Body.AsyncIndependent
                ? DescribeAsync(choice, plan, reachable) : null);
    }
}
