// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using RetainedEffects;

namespace PureEffects;

// One package, fixed (int, int) -> int contracts. Host names refer to exact
// checked signatures in that package. Nothing here supplies a host binding.
internal sealed record Bound(ImmutableHashSet<string> Uses, ImmutableHashSet<int> MayDemand)
{
    internal static Bound Infer(Advisory body) =>
        new([.. body.Hosts.Select(h => h.Contract.Name)], [.. body.RequiredArguments]);

    // 'pure' is an optional assertion on the body. It says nothing about
    // termination, failure, which inputs are forced, or the producers of those inputs.
    internal void AssertPure()
    {
        if (!Uses.IsEmpty) throw new InvalidDataException("Body introduces a host dependency.");
    }

    internal void Accept(Bound implementation)
    {
        if (!implementation.Uses.IsSubsetOf(Uses) || !implementation.MayDemand.IsSubsetOf(MayDemand))
            throw new InvalidDataException("Implementation widens effects or input demand.");
    }
}

internal sealed record Producer(Site Slot, string Host);
internal sealed record Application(Bound Callback, ImmutableHashSet<int> Invocations,
    ImmutableHashSet<string> CallbackUses, ImmutableHashSet<Producer> Inputs)
{
    internal ImmutableHashSet<string> Possible => CallbackUses.Union(Inputs.Select(p => p.Host));
}

internal sealed class Inference(EntryPackage package)
{
    private Advisory Binary(string entry)
    {
        var summary = package.Analyze(entry);
        if (summary.Inputs is not ["int", "int"] || summary.Output != "int" ||
            summary.Requirements.Any(h => h.Effect != Effect.Read))
            throw new InvalidDataException("Expected a binary integer definition with at most read effects.");
        return Advisory.Read(package, entry);
    }

    // A lazy two-element map, observed through a checked binary consumer.
    // Formal 0 is the current element, formal 1 the shared lexical capture.
    // A null producer denotes an already available value. This operation
    // substitutes the effect variable. It never invokes the callback.
    internal Application Map(string consumer, string callback, Producer? left, Producer? right,
        Producer? capture, Bound? ceiling = null)
    {
        var observer = Bound.Infer(Binary(consumer));
        observer.AssertPure();
        var definition = Binary(callback);
        var bound = Bound.Infer(definition);
        ceiling?.Accept(bound); // Even an unused callback must meet its interface.
        var sites = observer.MayDemand;
        ImmutableHashSet<string> uses = sites.IsEmpty ? [] :
            [.. definition.Hosts.Where(h => h.Possible).Select(h => h.Contract.Name)];
        var inputs = ImmutableHashSet.CreateBuilder<Producer>();
        foreach (int index in sites)
        {
            if (bound.MayDemand.Contains(0) && (index == 0 ? left : right) is { } element)
                inputs.Add(element);
            if (bound.MayDemand.Contains(1) && capture != null)
                inputs.Add(capture);
        }
        return new(bound, sites, uses, inputs.ToImmutable());
    }
}
