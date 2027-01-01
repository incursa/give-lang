// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace Monad.Runtime;

internal static class ProviderActivation
{
    internal static ValueTask<int> One(Func<int, CancellationToken, Task<int>> read,
        int x, CancellationToken token) => Activate(new Unary(read, x), token);

    internal static ValueTask<int> Two(Func<int, int, CancellationToken, Task<int>> read,
        int x, int y, CancellationToken token) => Activate(new Binary(read, x, y), token);

    private interface IRead
    {
        Task<int> Invoke(CancellationToken token);
    }

    private readonly struct Unary(Func<int, CancellationToken, Task<int>> read, int x) : IRead
    {
        public Task<int> Invoke(CancellationToken token) => read(x, token);
    }

    private readonly struct Binary(Func<int, int, CancellationToken, Task<int>> read, int x, int y) : IRead
    {
        public Task<int> Invoke(CancellationToken token) => read(x, y, token);
    }

    // This frame runs exactly once. Use the same .NET context boundary as a
    // compiler-generated async method, even with suppressed execution flow.
    // Neither the reader nor its arguments belong to the resumption state.
    private static ValueTask<int> Activate<T>(T read, CancellationToken token) where T : struct, IRead
    {
        var activation = new Activation<T>(read, token);
        AsyncValueTaskMethodBuilder<int>.Create().Start(ref activation);
        return activation.Result;
    }

    private struct Activation<T>(T read, CancellationToken token) : IAsyncStateMachine where T : struct, IRead
    {
        internal ValueTask<int> Result;

        public void MoveNext()
        {
            try { Result = Invoke(); }
            catch (Exception error)
            {
                // Publish even synchronous throws through the returned ValueTask.
                // Keep matching OCE identity and classify before restoration can cancel.
                var failed = AsyncValueTaskMethodBuilder<int>.Create();
                failed.SetException(error);
                Result = failed.Task;
            }
        }

        private readonly ValueTask<int> Invoke()
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var task = read.Invoke(token) ?? throw new InvalidDataException("A CLR read returned a null task.");
                // Enter the settlement helper *inside* the provider's context.
                // Even an unchanged context can mutate on a foreign completion.
                return task.IsCompleted ? new(task.GetAwaiter().GetResult()) : Settle(task, token);
            }
            catch (OperationCanceledException error) when (Mismatch(error, token))
            {
                throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
            }
        }

        public readonly void SetStateMachine(IAsyncStateMachine stateMachine) =>
            throw new InvalidOperationException("Provider activation cannot suspend.");
    }

    private static bool Mismatch(OperationCanceledException error, CancellationToken token) =>
        !token.IsCancellationRequested || error.CancellationToken != token;

    private static async ValueTask<int> Settle(Task<int> task, CancellationToken token)
    {
        try { return await task.ConfigureAwait(false); }
        catch (OperationCanceledException error) when (Mismatch(error, token))
        {
            throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
        }
    }
}
