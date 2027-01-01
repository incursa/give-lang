// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Data;

/// <summary>Evidence captured at the event. Dependencies are slot IDs, including
/// control and permission edges. A Select lists only its chosen value if known.</summary>
internal sealed record DataExplanation(int Index, int Id, string Reason, int[] Dependencies)
{
    internal static DataExplanation Capture(DataEvent item, DataNode? node, DemandMode mode,
        bool definite, int? selected, bool guardMismatch)
    {
        int[] dependencies = node == null ? [] : node.Guards.Select(Math.Abs)
            .Concat(node.After)
            .Concat(node.Op == "Select"
                ? selected is int arm ? [node.Inputs[0], arm] : [node.Inputs[0]]
                : node.Inputs)
            .Distinct().ToArray();

        var reason = item.Kind switch
        {
            "input" => "The host supplied the source value.",
            "start" when !definite => "Prefetch permits this operation while its branch is undecided.",
            "start" when node?.Op == "Select" => $"The condition selected slot {selected}.",
            "start" when !node!.After.IsEmpty => "Serial predecessors settled successfully or were skipped.",
            "start" when mode == DemandMode.Eager => "Eager execution requires every enabled operation.",
            "start" => "Demand is definite and all prerequisites are ready.",
            "ok" => "The operation produced a value.",
            "blocked" => "A required value, condition or serial predecessor failed to complete successfully.",
            "failed" => item.Error ?? "The operation failed.",
            "skipped" when guardMismatch => "A branch condition excluded this operation.",
            "skipped" => "No remaining consumer requires this operation.",
            "cancel-request" => "The last consumer released an active read.",
            "canceled" => "The provider acknowledged the requested stop.",
            "publish" => "The result is available. Other work may still be active.",
            "drain" => "All operations and provider cleanup have settled.",
            _ => throw new InvalidDataException("Unknown execution event.")
        };
        return new(item.Index, item.Id, reason, dependencies);
    }
}
