// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Detach a transform input into the verified entry's ordered leaf ports.</summary>
public static class TransformArguments
{
    public static object[] Bind(TransformPlan plan, object? input)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.InputLayout is not { } layout)
        {
            if (plan.Input == null)
                return input == null ? [] : throw new InvalidDataException("Nullary transform received an input.");
            return [ScalarRunner.OwnedArgument(plan.Input, input)];
        }
        if (input is not PublishedRecord record)
            throw new InvalidDataException("Expected a published record transform input.");
        return ScalarRunner.RecordArgument(layout, record);
    }
}
