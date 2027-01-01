// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>A provider owns one scope per shared state identity. A request
/// claims all of its groups together and releases them when its task settles.</summary>
public sealed class ResourceScope
{
    private bool exclusive;
    public int Waiting { get { lock (sync) return waiting.Count; } }
    private readonly Lock sync = new();
    private readonly HashSet<string> held = new(StringComparer.Ordinal);
    private readonly LinkedList<Request> waiting = new();
    private readonly AsyncLocal<Request?> current = new();

    private sealed class Request(string[] groups)
    {
        internal readonly string[] Groups = groups;
        // Allocated under the queue lock only when admission has to wait.
        internal TaskCompletionSource? Ready;
        internal CancellationToken WaitingToken;
        internal volatile bool Active;
    }

    /// <summary>Bind the provider's actual exclusion contract. The caller cannot
    /// narrow it or move the method to a different scope.</summary>
    public ResourceMethod<Func<T, CancellationToken, Task<R>>> Bind<T, R>(
        string[] groups, Func<T, CancellationToken, Task<R>> method) => new(this, Snapshot(groups), method);

    public ResourceMethod<Func<T, U, CancellationToken, Task<R>>> Bind<T, U, R>(
        string[] groups, Func<T, U, CancellationToken, Task<R>> method) => new(this, Snapshot(groups), method);

    /// <summary>Run a complete operation under the claim, including asynchronous
    /// cleanup. Waiting takes no worker thread. Conflicting requests enter in
    /// queue order. Do not nest operations on this scope.</summary>
    public Task<T> RunAsync<T>(string[] groups, Func<CancellationToken, Task<T>> body,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Execute(Snapshot(groups), body, token);
    }

    /// <summary>Exclude the whole receiver for the lifetime of an asynchronous
    /// operation, including provider settlement and cleanup.</summary>
    public Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> body,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Execute([], body, token);
    }

    internal static string[] Snapshot(string[] groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Length is < 1 or > 16) throw new ArgumentException("Expected 1..16 groups.", nameof(groups));
        var copy = (string[])groups.Clone();
        if (copy.Any(g => g is not { Length: > 0 and <= 200 } ||
                !(g[0] == '_' || char.IsAsciiLetter(g[0])) ||
                g.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c))) ||
            copy.Distinct(StringComparer.Ordinal).Count() != copy.Length)
            throw new ArgumentException("Expected distinct group identifiers.", nameof(groups));
        return copy;
    }

    /// <summary>Use the same queue from a synchronous caller. The calling
    /// thread waits for its grant and runs the callback itself.</summary>
    public T Run<T>(string[] groups, Func<T> body, CancellationToken token = default) =>
        RunSync(Snapshot(groups), body, token);

    /// <summary>Exclude all groups on this receiver, including future names.</summary>
    public T RunExclusive<T>(Func<T> body, CancellationToken token = default) =>
        RunSync([], body, token);

    private T RunSync<T>(string[] groups, Func<T> body, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(body);
        var node = Enqueue(groups, token);
        try
        {
            if (node.Value.Ready is { } signal)
            {
                // Nearby synchronous callbacks often hand off immediately.
                // Fall back to cancellation-aware waiting before yielding.
                SpinWait spinner = default;
                while (!node.Value.Active && !spinner.NextSpinWillYield && !token.IsCancellationRequested)
                    spinner.SpinOnce();
                if (!node.Value.Active) signal.Task.Wait(token);
            }
            token.ThrowIfCancellationRequested();
            current.Value = node.Value;
            return body();
        }
        finally { Release(node); }
    }

    internal async Task<T> Execute<T>(string[] groups, Func<CancellationToken, Task<T>> body, CancellationToken token)
    {
        var node = Enqueue(groups, token);
        try
        {
            if (node.Value.Ready is { } signal)
                await signal.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            current.Value = node.Value;
            return await body(token).ConfigureAwait(false);
        }
        finally { Release(node); }
    }

    private LinkedListNode<Request> Enqueue(string[] groups, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (current.Value is { Active: true })
            throw new InvalidOperationException("Nested access to the same resource scope is unsupported.");
        lock (sync)
        {
            var node = waiting.AddLast(new Request(groups));
            Admit();
            if (!node.Value.Active)
            {
                node.Value.WaitingToken = token;
                node.Value.Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            return node;
        }
    }

    private void Release(LinkedListNode<Request> node)
    {
        current.Value = null;
        lock (sync)
        {
            // Admission may have already removed a canceled waiter. Only
            // a granted request can release groups or the whole receiver.
            if (node.List != null) waiting.Remove(node);
            else if (node.Value.Active)
            {
                node.Value.Active = false;
                if (node.Value.Groups.Length == 0) exclusive = false;
                else held.ExceptWith(node.Value.Groups);
            }
            Admit();
        }
    }

    // Under sync. Pending compound claims prevent conflicting overtakes
    // without taking any partial ownership. Unrelated work can still pass.
    private void Admit()
    {
        if (exclusive || waiting.First == null) return;
        HashSet<string>? reserved = null;
        for (var node = waiting.First; node != null;)
        {
            var next = node.Next;
            var request = node.Value;
            // A cancellation callback can itself submit work before the
            // waiter's continuation runs. Don't reserve groups on its behalf.
            if (request.WaitingToken.IsCancellationRequested)
            {
                waiting.Remove(node);
                request.Ready!.SetResult(); // Both wait paths check the token before dispatch.
                node = next;
                continue;
            }
            if (request.Groups.Length == 0)
            {
                if (node == waiting.First && held.Count == 0)
                {
                    exclusive = true;
                    Grant(node);
                }
                return;
            }
            reserved ??= new(held, StringComparer.Ordinal);
            if (!reserved.Overlaps(request.Groups))
            {
                held.UnionWith(request.Groups);
                Grant(node);
            }
            reserved.UnionWith(request.Groups);
            node = next;
        }
    }

    private void Grant(LinkedListNode<Request> node)
    {
        waiting.Remove(node);
        node.Value.WaitingToken = default;
        node.Value.Active = true;
        node.Value.Ready?.SetResult();
    }
}

internal interface IResourceMethod
{
    ResourceScope Scope { get; }
    string[] Groups { get; }
}

/// <summary>A typed callback tied to a provider instance and a fixed set of groups.</summary>
public sealed class ResourceMethod<T> : IResourceMethod where T : Delegate
{
    internal ResourceMethod(ResourceScope scope, string[] groups, T method)
    {
        ArgumentNullException.ThrowIfNull(method);
        Scope = scope;
        Groups = groups;
        Method = method;
    }

    internal ResourceScope Scope { get; }
    internal string[] Groups { get; }
    internal T Method { get; }
    ResourceScope IResourceMethod.Scope => Scope;
    string[] IResourceMethod.Groups => Groups;
    public IReadOnlyList<string> AccessGroups => Array.AsReadOnly(Groups);
}
