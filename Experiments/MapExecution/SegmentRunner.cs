// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

public static class SegmentRunner
{
    public static long[][] Run(SegmentPlan plan, SegmentSource source, CancellationToken token = default) =>
        Bind(plan).Run(source, token);

    public static int Visit(SegmentPlan plan, SegmentSource source, Action<long, long> publish,
        CancellationToken token = default) => Bind(plan).Visit(source, token, publish);

    private static SegmentRules Bind(SegmentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        uint filters = 0;
        var stages = new Func<int, int>[plan.Stages.Length];
        for (int i = 0; i < stages.Length; i++)
        {
            var stage = plan.Stages[i];
            if (stage.Kind == "filter") filters |= 1u << i;
            stages[i] = value => MapRunner.Evaluate(stage.Body.Item, value, stage.Checked);
        }
        return new SegmentRules(plan.Framing, plan.Width, plan.Slice?.Offset ?? 0,
            plan.Slice?.Length ?? -1, plan.Reduction == "lengths", plan.Take ?? -1,
            plan.Predicate == null ? null : sample => MapRunner.Evaluate(plan.Predicate.Item, sample, plan.CheckedPredicate), stages, filters);
    }
}
