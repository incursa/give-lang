// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Lifetimes;

internal sealed class ScopedImport
{
    internal delegate bool TryRegister(Func<Task> callback);
    internal sealed record Invocation(Task<int> Value, Task Drain);

    private readonly Lock gate = new();
    private List<Task>? children = [];

    private ScopedImport() { }

    internal static Invocation Start(Func<TryRegister, Task<int>> provider)
    {
        var scope = new ScopedImport();
        Task<int> returned;
        try
        {
            returned = provider(scope.Register) ?? throw new InvalidOperationException("Missing provider task");
        }
        catch (Exception error)
        {
            returned = Task.FromException<int>(error);
        }

        var value = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new(value.Task, scope.CloseAndJoinAsync(returned, value).Unwrap());
    }

    private bool Register(Func<Task> callback)
    {
        TaskCompletionSource<Task> slot;
        lock (gate)
        {
            if (children is null) return false;
            // Reserve before calling out. Close can race even the synchronous part of callback().
            slot = new(TaskCreationOptions.RunContinuationsAsynchronously);
            children.Add(slot.Task.Unwrap());
        }

        try
        {
            slot.SetResult(callback() ?? throw new InvalidOperationException("Missing child task"));
        }
        catch (Exception error)
        {
            slot.SetException(error);
        }
        return true; // Admission says nothing about the callback's outcome.
    }

    private async Task<Task> CloseAndJoinAsync(Task<int> returned, TaskCompletionSource<int> value)
    {
        // Observe every terminal state, including provider failure with live children.
        await ((Task)returned).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        List<Task> admitted;
        lock (gate)
        {
            admitted = children!;
            children = null;
        }

        value.SetFromTask(returned);
        admitted.Add(returned);
        // Return the join itself through Unwrap so all faults survive, even when await throws one.
        return Task.WhenAll(admitted);
    }
}
