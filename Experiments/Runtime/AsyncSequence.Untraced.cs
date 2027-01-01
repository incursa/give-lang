// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace Monad.Runtime;

/// <summary>Continuation used only after an export has captured an absent recorder.</summary>
public interface IUntracedSequence
{
    bool AdvanceUntraced(CancellationToken token, ref int value, out ValueTask<int> pending);
}

public readonly partial struct AsyncSequence
{
    // Choose the recorder once per export. Within this lane retain the
    // provider's own context restoration and the independent settlement step.
    // Use stack-only activation when this runtime compiles dynamic code.
    // On Native AOT ordinary async methods give the optimizer smaller calls.
    // Neither choice depends on a provider identity or completion prediction.
    public static ValueTask<int> InvokeOneUntraced(
        Func<int, CancellationToken, Task<int>> read, int x, CancellationToken token) =>
        RuntimeFeature.IsDynamicCodeCompiled
            ? ProviderActivation.One(read, x, token)
            : AwaitOneUntraced(read, x, token);

    public static ValueTask<int> InvokeTwoUntraced(
        Func<int, int, CancellationToken, Task<int>> read, int x, int y, CancellationToken token) =>
        RuntimeFeature.IsDynamicCodeCompiled
            ? ProviderActivation.Two(read, x, y, token)
            : AwaitTwoUntraced(read, x, y, token);

    // These remain ordinary compiler-generated async methods. Their builder
    // restores provider changes to both ambient contexts on the completed
    // path and captures the provider context while a pending task settles.
    // Untraced calls need no export, slot, import name or second delegate in
    // the state carried across a suspension.
    private static async ValueTask<int> AwaitOneUntraced(
        Func<int, CancellationToken, Task<int>> read, int x, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var task = read(x, token) ?? throw new InvalidDataException("A CLR read returned a null task.");
            return task.IsCompletedSuccessfully ? task.Result : await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            throw;
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
        }
    }

    private static async ValueTask<int> AwaitTwoUntraced(
        Func<int, int, CancellationToken, Task<int>> read, int x, int y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var task = read(x, y, token) ?? throw new InvalidDataException("A CLR read returned a null task.");
            return task.IsCompletedSuccessfully ? task.Result : await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            throw;
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
        }
    }
}
