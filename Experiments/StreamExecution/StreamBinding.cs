// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.StreamExecution;

/// <summary>Ordered operations name the declared resource and identify its actual owner.
/// Operations and owners must remain stable and exclusive to the run through cleanup.</summary>
public sealed record OrderedProvider<T>(string Name, string Resource, object Owner, T Invoke) where T : Delegate;

/// <summary>Bind one independently constructed or deserialized plan without the compiler.
/// The same synchronous runtime implements generated stream entry points.</summary>
public static class StreamBinding
{
    public static StreamReport Run(Plan body, IEnumerable<byte[]> input, StreamOptions options,
        IReadOnlyDictionary<string, BufferOperation> kernels,
        OrderedProvider<BufferDecision> decision, OrderedProvider<BufferCommit> sink,
        CancellationToken token = default)
    {
        var bound = BindPlan(body, kernels, decision, sink);
        return OrderedStream.Run(input, options, bound.Project, decision.Invoke, bound.Transform,
            sink.Invoke, bound.Invert, token);
    }

    public static StreamReport RunOwned(Plan body, IEnumerable<StreamInput> input, StreamOptions options,
        IReadOnlyDictionary<string, BufferOperation> kernels,
        OrderedProvider<BufferDecision> decision, OrderedProvider<BufferCommit> sink,
        CancellationToken token = default)
    {
        var bound = BindPlan(body, kernels, decision, sink);
        return OrderedStream.ExecuteOwned(input, options, bound.Project, decision.Invoke, bound.Transform,
            sink.Invoke, bound.Invert ? static value => value == 0 ? 1 : 0 : static value => value != 0 ? 1 : 0, token);
    }

    private static (BufferOperation Project, BufferOperation Transform, bool Invert) BindPlan(Plan body,
        IReadOnlyDictionary<string, BufferOperation> kernels,
        OrderedProvider<BufferDecision> decision, OrderedProvider<BufferCommit> sink)
    {
        var plan = StreamPlan.Create(body);
        ArgumentNullException.ThrowIfNull(kernels);
        var available = new Dictionary<string, BufferOperation>(kernels, StringComparer.Ordinal);
        BufferOperation Resolve(int slot)
        {
            string name = body.Steps[slot - 1].Activity.Name;
            return available.TryGetValue(name, out var operation) && operation != null
                ? operation : throw new InvalidDataException($"Missing buffer operation '{name}'.");
        }

        void Validate<T>(int slot, OrderedProvider<T> provider) where T : Delegate
        {
            var activity = body.Steps[slot - 1].Activity;
            if (provider?.Owner == null || provider.Invoke == null || provider.Resource != activity.Resource ||
                provider.Name != activity.Name)
                throw new InvalidDataException($"Invalid ordered provider for '{activity.Name}'.");
        }

        Validate(plan.Decide, decision);
        Validate(plan.Commit, sink);
        if (ReferenceEquals(decision.Owner, sink.Owner))
            throw new InvalidDataException("The decision and sink cannot share an owner.");
        return (Resolve(plan.Project), Resolve(plan.Transform), plan.Invert);
    }
}
