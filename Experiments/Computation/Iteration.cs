// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation;

/// <summary>Finite, interruptible iteration. A caller supplies a count, a signed range, a byte
/// sequence or text, the initial state and references to outer values. The step receives
/// the current state, index, octet or Unicode scalar, and the same lazy bindings. Only an
/// iteration can consume its private (stop, next) result.</summary>
public static class Iteration
{
    public static bool IsOperation(string name) => name is "Iterate" or "IterateBytes" or "IterateText" or "IterateRange";

    // An explicit range supplies (start, seed, end, captures...). The step
    // receives (state, index, end, captures...). The end is strict at entry,
    // even when the step doesn't use it. Other captures stay lazy.
    public static bool IsRange(string name) => name.StartsWith("IterateRange.", StringComparison.Ordinal);
    internal static bool UsesRanges(Plan plan) => plan.Steps.Any(s => IsRange(s.Activity.Name));

    public static string? StepName(string name) =>
        name.StartsWith("Iterate.", StringComparison.Ordinal) ? name[8..] :
        IsRange(name) ? name[13..] :
        name.StartsWith("IterateBytes.", StringComparison.Ordinal) ? name[13..] :
        name.StartsWith("IterateText.", StringComparison.Ordinal) ? name[12..] : null;

    // A private step can be present even if no root selects its caller.
    internal static bool UsesCharacters(Plan plan) => IsStep(plan) && plan.Steps.Length >= 2 &&
        plan.Steps[1].Activity.Type == "char" || plan.Steps.Any(s =>
            s.Activity.Name.StartsWith("IterateText.", StringComparison.Ordinal) ||
            s.Activity.Name is "Same" or "Different" && s.Activity.Inputs is [var left, _] &&
            plan.Steps[left - 1].Activity.Type == "text");

    internal static bool Uses(Plan plan) => plan.Steps.Any(s => StepName(s.Activity.Name) != null);
    internal static bool IsStep(Plan plan) => plan.Steps[plan.Result - 1].Activity.Name is "IterationResult" or "BlockResult";
    internal static bool IsBlock(Plan plan) => plan.Steps[plan.Result - 1].Activity.Name == "BlockResult";
    internal static bool UsesBlocks(Plan plan) => IsBlock(plan) || plan.Steps.Any(s =>
        s.Activity.Name == "BlockState" || s.Activity.Name.StartsWith("BlockField.", StringComparison.Ordinal));

    // Private positional products used only at a block step boundary. All
    // elements are owned. Neither callable nor borrowed values are captured.
    internal static bool Locals(string? type) => type is not null &&
        type.StartsWith("locals.", StringComparison.Ordinal) &&
        type[7..].Split('.').All(Scalar);

    internal static bool StateOperation(Activity a, ReadOnlySpan<string> inputs)
    {
        if (a.Form != Form.Apply || a.Effect != Effect.Pure) return false;
        if (a.Name == "BlockState") return Locals(a.Type) && inputs.SequenceEqual(a.Type[7..].Split('.'));
        if (!a.Name.StartsWith("BlockField.", StringComparison.Ordinal) ||
            inputs is not [var state] || !Locals(state) ||
            !int.TryParse(a.Name.AsSpan(11), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int index) ||
            a.Name != "BlockField." + index.ToString(System.Globalization.CultureInfo.InvariantCulture)) return false;
        var types = state[7..].Split('.');
        return (uint)index < (uint)types.Length && types[index] == a.Type;
    }

    private static bool Scalar(string kind) => ScalarPlan.IsScalar(kind);

    internal static bool ValidResult(Plan plan, Activity a, ReadOnlySpan<string> inputs) =>
        a.Id == plan.Result && a.Id == plan.Steps.Length && a.Form == Form.Apply && a.Effect == Effect.Pure &&
        a.Guards.IsEmpty && inputs is ["bool", var state] &&
        (Scalar(state) || a.Name == "BlockResult" && Locals(state)) && a.Type == "iteration." + state &&
        plan.Steps[0].Activity is { Form: Form.Argument } seed && seed.Type == state &&
        plan.Steps[1].Activity is { Form: Form.Argument, Type: "int" or "char" } &&
        plan.Steps.Skip(2).TakeWhile(s => s.Activity.Form == Form.Argument).All(s => Scalar(s.Activity.Type));

    // The parent needs one completion edge on exactly the step's ordered
    // resource. Combining distinct resources or grouped writes would either
    // invent ordering or lose a mandatory root.
    public static (Effect Effect, string? Resource) Effects(Plan step)
    {
        string? resource = null;
        bool read = false;
        foreach (var s in step.Steps)
        {
            var activity = s.Activity;
            if (activity.Effect == Effect.Read) read = true;
            if (activity.Effect != Effect.Ordered) continue;
            if (!activity.Groups.IsDefault || resource != null && resource != activity.Resource)
                throw new InvalidDataException("A loop requires one ungrouped ordered resource.");
            resource = activity.Resource;
        }
        return (resource != null ? Effect.Ordered : read ? Effect.Read : Effect.Pure, resource);
    }

    internal static bool Matches(Activity call, ReadOnlySpan<string> inputs, Plan step)
    {
        if (inputs.Length < 2 || !IsStep(step) || call.Type != inputs[1] ||
            step.Steps[step.Result - 1].Activity.Type != "iteration." + call.Type) return false;
        string item = step.Steps[1].Activity.Type;
        if (IsRange(call.Name))
        {
            if (inputs.Length < 3 || inputs[0] != "int" || inputs[2] != "int" || item != "int") return false;
        }
        else if (call.Name.StartsWith("IterateText.", StringComparison.Ordinal))
        {
            if (inputs[0] != "text" || item != "char") return false;
        }
        else if (item != "int" || (call.Name.StartsWith("Iterate.", StringComparison.Ordinal)
            ? inputs[0] != "int" : inputs[0] is not ("bytes" or "view"))) return false;
        int index = 0;
        foreach (var slot in step.Steps)
        {
            if (slot.Activity.Form != Form.Argument) break;
            if (index >= inputs.Length || index >= 2 && slot.Activity.Type != inputs[index]) return false;
            index++;
        }
        return index == inputs.Length;
    }
}
