// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Shares verified read-only table views. Each invocation validates
/// its dynamic arguments in FrozenReader.Inputs order before evaluation.
/// Optional iteration limits apply across all visits in one invocation.</summary>
public sealed class FrozenRunner
{
    private readonly ScalarPlan plan;
    private readonly object[] template;
    private readonly int[] positions;

    public FrozenRunner(FrozenReader reader, FrozenTable table, string approvedPin)
    {
        ArgumentNullException.ThrowIfNull(reader);
        reader.Validate(table, approvedPin);
        plan = reader.Plan;
        var references = reader.References;
        template = new object[plan.InputLayout?.Leaves.Length ?? 1];
        positions = new int[template.Length - references.Length];
        int slot = 0, dynamicSlot = 0;
        for (int i = 0; i < template.Length; i++)
        {
            if (plan.InputLayout == null || plan.InputLayout.Leaves[i] == "bytes")
            {
                template[i] = table.Resolve(slot, references[slot]);
                slot++;
            }
            else positions[dynamicSlot++] = i;
        }
    }

    public object Run() => Run([]);
    public object RunChecked() => RunChecked([]);
    public object Run(object[] inputs, CancellationToken token = default, IterationOptions? iterations = null) =>
        Invoke(inputs, true, token, iterations);
    public object RunChecked(object[] inputs, CancellationToken token = default, IterationOptions? iterations = null) =>
        Invoke(inputs, false, token, iterations);

    private object Invoke(object[] inputs, bool guided, CancellationToken token, IterationOptions? iterations)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Length != positions.Length)
            throw new InvalidDataException($"Expected {positions.Length} dynamic arguments.");
        var frame = positions.Length == 0 ? template : (object[])template.Clone();
        for (int i = 0; i < positions.Length; i++)
        {
            int field = positions[i];
            frame[field] = ScalarRunner.DynamicArgument(plan.InputLayout!.Leaves[field], inputs[i]);
        }
        return ScalarRunner.ExecuteFrozen(plan, plan.Input == "bytes" ? frame[0] : frame, guided, token, iterations);
    }
}

public static partial class ScalarRunner
{
    internal static object DynamicArgument(string type, object? value) => OwnedArgument(type, value);

    internal static object ExecuteFrozen(ScalarPlan plan, object argument, bool guided,
        CancellationToken token, IterationOptions? iterations)
    {
        token.ThrowIfCancellationRequested();
        object result = Execute(plan, plan.Body, argument, 0, guided ? plan.Proof : null,
            session: plan.UsesIteration ? new IterationSession(token, iterations) : null);
        token.ThrowIfCancellationRequested();
        return PublishValue(plan, result);
    }
}
