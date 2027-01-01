// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace WorkerChecks;

internal sealed class EntryLanes : WorkLanes<int, IterationOptions?, int>
{
    private readonly EntryRunner[] runners;
    private readonly int arity;
    private readonly bool strict;

    internal EntryLanes(LinkedEntry link, int workers, int capacity, bool strict = true)
        : base(workers, capacity)
    {
        var verified = EntryRegistry.Revalidate(link, out _);
        var entry = verified.Entry;
        if (!entry.Requirements.IsEmpty || !verified.Bindings.IsEmpty || verified.Library != null ||
            entry.Inputs.Length > 64 || entry.Inputs.Any(t => t != "int") || entry.Output != "int")
            throw new InvalidDataException("Expected a closed pure entry with up to 64 int arguments and an int result.");

        arity = entry.Inputs.Length;
        this.strict = strict;
        runners = new EntryRunner[workers];
        for (int i = 0; i < workers; i++)
            runners[i] = new EntryRunner(verified, (_, _) => throw new InvalidOperationException("Host call"));
    }

    internal Admission TrySubmit(ReadOnlySpan<int> arguments, out Task<int>? result,
        CancellationToken token = default, IterationOptions? iterations = null)
    {
        if (arguments.Length != arity) throw new ArgumentException($"Expected {arity} inputs.", nameof(arguments));
        return Submit(arguments, iterations, out result, token);
    }

    protected override int Execute(int lane, int[] items, IterationOptions? iterations, CancellationToken token)
    {
        var arguments = Array.ConvertAll(items, static i => (object)i);
        return (int)(strict ? runners[lane].RunChecked(arguments, token, iterations)
                            : runners[lane].Run(arguments, token, iterations));
    }
}
