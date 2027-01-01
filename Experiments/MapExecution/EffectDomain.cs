// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;
using System.Runtime.CompilerServices;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Application-local admission for ordered host callbacks.
/// Supply the same domain to independent links sharing physical receivers.</summary>
public sealed class EffectDomain
{
    private static readonly ConditionalWeakTable<object, EffectDomain> Domains = new();
    internal static EffectDomain Shared(object key, EffectDomain? requested)
    {
        var domain = Domains.GetValue(key, _ => requested ?? new());
        if (requested != null && requested != domain)
            throw new InvalidOperationException("One application link cannot use multiple effect domains.");
        return domain;
    }
    private readonly object gate = new();
    private readonly Dictionary<string, string> receivers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> scopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResourceScope> queues = new(StringComparer.Ordinal);

    /// <summary>Return the provider queue so other clients can cooperate
    /// with package requests, including asynchronous users of RunAsync.</summary>
    public ResourceScope Scope(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            if (!queues.TryGetValue(name, out var queue)) queues.Add(name, queue = new());
            return queue;
        }
    }

    internal void Register(IEnumerable<HostBinding> bindings)
    {
        var names = bindings.Where(b => b.Contract.Effect == Effect.Ordered)
            .Select(b => (Resource: b.Contract.Resource!, Scope: b.Scope!)).Distinct().ToArray();
        lock (gate)
        {
            // Link has already established a bijection within this batch.
            foreach (var (resource, scope) in names)
                if (receivers.TryGetValue(resource, out var prior) && prior != scope ||
                    scopes.TryGetValue(scope, out var alias) && alias != resource)
                    throw new InvalidDataException("Inconsistent receiver identity across application links.");
            foreach (var (resource, scope) in names)
            {
                receivers[resource] = scope;
                scopes[scope] = resource;
            }
        }
    }

    internal object Invoke(HostBinding binding, CancellationToken token, Func<object> invoke)
    {
        if (binding.Contract.Effect != Effect.Ordered) return invoke();
        var queue = Scope(binding.Scope!);
        return binding.Contract.Groups.IsDefault ? queue.RunExclusive(invoke, token) :
            queue.Run([.. binding.Contract.Groups], invoke, token);
    }

    internal Task<object> InvokeAsync(HostBinding binding, CancellationToken token,
        Func<CancellationToken, Task<object>> invoke)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        if (binding.Contract.Effect != Effect.Ordered) return invoke(token);
        var queue = Scope(binding.Scope!);
        return binding.Contract.Groups.IsDefault ? queue.RunExclusiveAsync(invoke, token) :
            queue.RunAsync([.. binding.Contract.Groups], invoke, token);
    }
}
