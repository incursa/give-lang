// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Monad.Compiler;

// A synchronous trampoline for mutually recursive grammar and binding rules.
// The compiler supplies a resumable frame for each rule. Start only saves the
// frame. An await schedules the child, and only this loop resumes a parent.
// There are no tasks, worker threads, shared queues or recursive continuations.
internal abstract class Traversal : INotifyCompletion
{
    protected IAsyncStateMachine machine = null!;
    protected Traversal? child;
    internal ExceptionDispatchInfo? failure;
    private Traversal? parent;

    protected void Execute()
    {
        Traversal? current = this;
        while (current != null)
        {
            current.machine.MoveNext();
            if (current.IsCompleted) current = current.parent;
            else
            {
                var next = current.child!;
                next.parent = current;
                current = next;
            }
        }
    }

    public bool IsCompleted { get; protected set; }
    void INotifyCompletion.OnCompleted(Action continuation) => throw new NotSupportedException();
}

[AsyncMethodBuilder(typeof(Traversal<>))]
internal sealed class Traversal<T> : Traversal
{
    private T result = default!;

    public static Traversal<T> Create() => new();
    public Traversal<T> Task => this;
    public void Start<TStateMachine>(ref TStateMachine state) where TStateMachine : IAsyncStateMachine =>
        machine = state;
    public void SetStateMachine(IAsyncStateMachine state) => machine = state;

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter next, ref TStateMachine state)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine =>
        child = (Traversal)(INotifyCompletion)next;

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter next, ref TStateMachine state)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine =>
        AwaitOnCompleted(ref next, ref state);

    public Traversal<T> GetAwaiter() => this;
    public void SetResult(T value)
    {
        result = value;
        IsCompleted = true;
    }

    public void SetException(Exception error)
    {
        // Keep the original throw site as an error unwinds through many rules.
        failure = child?.failure is { } cause && ReferenceEquals(cause.SourceException, error)
            ? cause : ExceptionDispatchInfo.Capture(error);
        IsCompleted = true;
    }

    public T GetResult()
    {
        failure?.Throw();
        return result;
    }

    internal T Run()
    {
        if (!IsCompleted) Execute();
        return GetResult();
    }
}
