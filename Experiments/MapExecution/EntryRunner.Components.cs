// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

// Immutable fields in exact port order. Only inactive padding may be shared
// across invocations. No carrier escapes to host code, even for identity.
internal sealed class ComponentRow(object[] fields)
{
    internal object[] Fields { get; } = fields;
}

public sealed partial class EntryRunner
{
    // Only the source binder can authorize this route. A deserialized entry
    // package still has no permission to receive records or raw columns.
    internal static EntryRunner ForComponent(EntryRegistry registry, EntrySummary root)
    {
        if (registry.Library != null || !root.Requirements.IsEmpty ||
            !ReferenceEquals(root, registry.Analyze(root.Name)))
            throw new InvalidDataException("Expected a pure component with an exact checked signature.");
        return new((registry, root, null), null, 65536, null, null);
    }

    // The binder supplies detached, validated products. No field is a
    // pending expression, so each scheduler can use its own settled carrier.
    private static object CheckedInput(object value) => value is ComponentRow row
        ? new Product([.. row.Fields.Select(x => new Cell { Value = CheckedInput(x) })]) : value;

    private static object PreparedInput(object value) => value is ComponentRow row
        ? new FoldRecord([.. row.Fields.Select(PreparedInput)]) : value;

    // Input validators are real Give computations. One budget covers every
    // validator, its dependencies and the actual call, including nested loops.
    internal sealed class ComponentExecution
    {
        private readonly bool reference;
        internal IterationSession Session { get; }
        internal Calls? Calls { get; }

        internal ComponentExecution(bool reference, CancellationToken token, IterationOptions? options, int? limit)
        {
            this.reference = reference;
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            Session = new(token, options);
            if (limit is int n) Calls = new(n);
        }

        internal object Invoke(EntryRunner method, object[] args, bool validator = false)
        {
            Session.Check();
            if (validator) Calls?.Admit();
            return reference
                ? method.RunCheckedCore(args, Session.Token, null, null, null, component: this)
                : method.RunCore(args, Session.Token, null, null, this);
        }
    }
}
