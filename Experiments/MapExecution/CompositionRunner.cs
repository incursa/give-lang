// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Identifies the failed call in a composition. Ordinal is zero-based.</summary>
public sealed class CompositionException(string entry, string part, int ordinal, Exception cause)
    : InvalidOperationException($"Entry '{entry}' failed at call {ordinal} ('{part}'). {cause.Message}", cause)
{
    public string Entry { get; } = entry;
    public string Part { get; } = part;
    public int Ordinal { get; } = ordinal;
}

/// <summary>Each call must return successfully before admitting the next one.
/// Only immutable plan data and lazy proofs are shared across invocations.</summary>
public static class CompositionRunner
{
    public static object Run(ScalarComposition composition, string entry, object? input = null,
        CancellationToken token = default) => Run(composition, entry, input, token, null);

    public static object Run(ScalarComposition composition, string entry, object? input,
        CancellationToken token, IterationOptions? iterations)
    {
        ArgumentNullException.ThrowIfNull(composition);
        token.ThrowIfCancellationRequested();
        return Execute(composition, entry, input, token, composition.Analyze(entry), new(token, iterations));
    }

    public static object RunChecked(ScalarComposition composition, string entry, object? input = null,
        CancellationToken token = default) => RunChecked(composition, entry, input, token, null);

    public static object RunChecked(ScalarComposition composition, string entry, object? input,
        CancellationToken token, IterationOptions? iterations) => Execute(composition, entry, input, token, null, new(token, iterations));

    internal static object Execute(ScalarComposition composition, string entry, object? value,
        CancellationToken token, CompositionProof? proof, IterationSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(composition);
        session ??= new(token, null);
        var calls = composition.Entry(entry).Calls;
        for (int i = 0; i < calls.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string name = calls[i];
            try
            {
                // ScalarRunner validates each argument, snapshotting mutable arrays.
                value = ScalarRunner.RunWithProof(composition.Parts[name], value, proof?.Stages[i], session);
            }
            catch (Exception e) when (e is ArithmeticException or ArgumentOutOfRangeException
                or ContractException or InvalidDataException)
            {
                throw new CompositionException(entry, name, i, e);
            }
        }
        token.ThrowIfCancellationRequested();
        return value!;
    }
}
