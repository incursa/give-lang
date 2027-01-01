// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>Compiled async operations. Generated code initializes a private plan
/// once per export. Only indices and static operations belong in the plan.</summary>
public sealed class AsyncFrame(int count, CancellationToken cancellationToken)
{
    public AsyncFrame(int count) : this(count, default) { }

    private int[]? roots;
    private List<(int Index, string Receiver, string[] Groups)>? bindings;

    // Generated once per grouped import. Check all receiver identities and
    // method contracts before any effect, including calls on dormant paths.
    public void BindResource(int index, string receiver, string[] groups) =>
        (bindings ??= []).Add((index, receiver, ResourceScope.Snapshot(groups)));

    private object[] CheckBindings(object[] arguments)
    {
        if (bindings == null) return arguments;
        // Check and invoke the same methods, even if the caller reuses its
        // argument array while an operand or a resource claim is pending.
        arguments = (object[])arguments.Clone();
        var receivers = new Dictionary<string, ResourceScope>(StringComparer.Ordinal);
        foreach (var (index, receiver, groups) in bindings)
        {
            if (arguments[index] is not IResourceMethod method || groups.Length != method.Groups.Length ||
                !groups.All(group => method.Groups.Contains(group, StringComparer.Ordinal)))
                throw new ArgumentException($"Provider group mismatch for '{receiver}'.");
            if (receivers.TryGetValue(receiver, out var scope))
            {
                if (!ReferenceEquals(scope, method.Scope))
                    throw new ArgumentException($"All methods on '{receiver}' must share a scope.");
            }
            else
            {
                // Statically independent roles have no predecessor edges
                // between them. Silently aliasing them would lose source order.
                if (receivers.ContainsValue(method.Scope))
                    throw new ArgumentException($"Receiver '{receiver}' aliases another resource.");
                receivers.Add(receiver, method.Scope);
            }
        }
        return arguments;
    }

    private delegate Task<object?> Step(Invocation call);
    private readonly Step[] steps = new Step[count + 1];
    private void Install(int id, Step compute) => steps[id] = compute;

    // Create the memo cell on first demand. Only its winning factory can invoke
    // the provider, even if two sibling continuations request it concurrently.
    private sealed class Invocation(Step[] plan, object[] arguments, CancellationToken token)
    {
        private readonly Lazy<Task<object?>>?[] slots = new Lazy<Task<object?>>?[plan.Length];
        public readonly object[] Arguments = arguments;
        public readonly CancellationToken Token = token;
        public readonly CallbackTrace? Trace = CallbackTrace.Current;

        public Task<object?> Get(int id) => (Volatile.Read(ref slots[id]) ?? Claim(id)).Value;

        private Lazy<Task<object?>> Claim(int id)
        {
            var cell = new Lazy<Task<object?>>(() =>
            {
                var task = plan[id](this);
                return task.IsCompletedSuccessfully ? task : Capture(id, task);
            });
            return Interlocked.CompareExchange(ref slots[id], cell, null) ?? cell;
        }

        public async ValueTask<(object?, object?)> Operands(int left, int right)
        {
            var a = Get(left);
            var b = Get(right);
            if (!a.IsCompletedSuccessfully || !b.IsCompletedSuccessfully)
                await Join([a, b]).ConfigureAwait(false);
            return (a.Result, b.Result);
        }

        public async Task<T> Result<T>(int id, int[]? completions)
        {
            Token.ThrowIfCancellationRequested();
            object? result;
            try
            {
                // Admit every required completion, even when another root
                // fails immediately. Join preserves distinct failed occurrences.
                if (completions != null) await Join([.. completions.Select(Get)]).ConfigureAwait(false);
                result = await Get(id).ConfigureAwait(false);
            }
            catch (Faults faults)
            {
                if (faults.Errors.Length == 1)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(faults.Errors[0].Error);
                throw new AggregateException(faults.Errors.Select(f => f.Error));
            }
            Token.ThrowIfCancellationRequested();
            return Validate((T)result!);
        }
    }

    public Task<T> Invoke<T>(int id, object[] arguments, CancellationToken token)
    {
        return new Invocation(steps, CheckBindings(arguments), token).Result<T>(id, roots);
    }

    public Task<T> Result<T>(int id) => Invoke<T>(id, [], cancellationToken);
    public void Argument(int id, int index) => Install(id, call => Task.FromResult<object?>(call.Arguments[index]));

    private static async Task<object?> Capture(int id, Task<object?> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch (Exception error) when (error is not (Faults or OperationCanceledException))
        {
            throw new Faults([(id, error)]);
        }
    }

    public void Value(int id, object value) => Install(id, _ => Task.FromResult<object?>(value));

    public void Copy(int id, int input) => Install(id, call => call.Get(input));

    public void Select(int id, int condition, int yes, int no) => Install(id, async call =>
    {
        var predicate = (int)(await call.Get(condition).ConfigureAwait(false))!;
        call.Token.ThrowIfCancellationRequested();
        return await call.Get(predicate != 0 ? yes : no).ConfigureAwait(false);
    });

    public void Unary<T, TResult>(int id, int input, Func<T, TResult> operation) => Install(id, async call =>
    {
        var value = await call.Get(input).ConfigureAwait(false);
        call.Token.ThrowIfCancellationRequested();
        return operation((T)value!);
    });

    public void Binary<T, U, TResult>(int id, int left, int right, Func<T, U, TResult> operation) =>
        Install(id, async call =>
        {
            // Admit both operands before awaiting either. WhenAll joins every
            // admitted task on failure or cancellation as well as on success.
            var (a, b) = await call.Operands(left, right).ConfigureAwait(false);
            call.Token.ThrowIfCancellationRequested();
            return operation((T)a!, (U)b!);
        });

    // Preserve the original unary entry points for already emitted callers.
    public void Pure<T, TResult>(int id, int input, Func<T, TResult> callback) =>
        PureOne(id, input, callback, "", "");

    public void Read<T, TResult>(int id, int input, Func<T, CancellationToken, Task<TResult>> callback) =>
        ReadOne(id, input, callback, "", "");

    public void PureOne<T, R>(int id, int input, Func<T, R> callback, string export, string name) =>
        Import<R>(id, input, 0, export, name, false,
            (call, a, _) => new ValueTask<R>(callback(Validate((T)a!))));

    public void PureTwo<T, U, R>(int id, int left, int right, Func<T, U, R> callback, string export, string name) =>
        Import<R>(id, left, right, export, name, false,
            (call, a, b) => new ValueTask<R>(callback(Validate((T)a!), Validate((U)b!))));

    public void ReadOne<T, R>(int id, int input, Func<T, CancellationToken, Task<R>> callback, string export, string name) =>
        Import<R>(id, input, 0, export, name, true,
            (call, a, _) => Required(callback(Validate((T)a!), call.Token)));

    public void ReadTwo<T, U, R>(int id, int left, int right, Func<T, U, CancellationToken, Task<R>> callback,
        string export, string name) =>
        Import<R>(id, left, right, export, name, true,
            (call, a, b) => Required(callback(Validate((T)a!), Validate((U)b!), call.Token)));

    public void BindPureOne<T, R>(int id, int input, int index, string export, string name) =>
        Import<R>(id, input, 0, export, name, false,
            (call, a, _) => new ValueTask<R>(((Func<T, R>)call.Arguments[index])(Validate((T)a!))));

    public void BindPureTwo<T, U, R>(int id, int left, int right, int index, string export, string name) =>
        Import<R>(id, left, right, export, name, false,
            (call, a, b) => new ValueTask<R>(((Func<T, U, R>)call.Arguments[index])(Validate((T)a!), Validate((U)b!))));

    public void BindReadOne<T, R>(int id, int input, int index, string export, string name) =>
        Import<R>(id, input, 0, export, name, true,
            (call, a, _) => Required(((Func<T, CancellationToken, Task<R>>)call.Arguments[index])(Validate((T)a!), call.Token)));

    public void BindReadTwo<T, U, R>(int id, int left, int right, int index,
        string export, string name) =>
        Import<R>(id, left, right, export, name, true,
            (call, a, b) => Required(((Func<T, U, CancellationToken, Task<R>>)call.Arguments[index])(Validate((T)a!), Validate((U)b!), call.Token)));

    public void BindGroupedOne<T, R>(int id, int input, int index, string export, string name) =>
        Import<R>(id, input, 0, export, name, true,
            (call, a, _) => Required(((ResourceMethod<Func<T, CancellationToken, Task<R>>>)call.Arguments[index])
                .Method(Validate((T)a!), call.Token)), index);

    public void BindGroupedTwo<T, U, R>(int id, int left, int right, int index, string export, string name) =>
        Import<R>(id, left, right, export, name, true,
            (call, a, b) => Required(((ResourceMethod<Func<T, U, CancellationToken, Task<R>>>)call.Arguments[index])
                .Method(Validate((T)a!), Validate((U)b!), call.Token)), index);

    internal static ValueTask<R> Required<R>(Task<R>? task) =>
        new(task ?? throw new InvalidDataException("A CLR read returned a null task."));

    private void Import<R>(int id, int left, int right, string export, string name, bool read,
        Func<Invocation, object?, object?, ValueTask<R>> invoke, int groupedIndex = -1) => Install(id, async call =>
    {
        object? a, b = null;
        if (right == 0) a = await call.Get(left).ConfigureAwait(false);
        else (a, b) = await call.Operands(left, right).ConfigureAwait(false);
        call.Token.ThrowIfCancellationRequested();
        if (groupedIndex >= 0)
        {
            // No ownership while awaiting operands. Only the provider task
            // and result snapshot run under the instance claim.
            var method = (IResourceMethod)call.Arguments[groupedIndex];
            return await method.Scope.Execute(method.Groups, _ => InvokeProvider(), call.Token).ConfigureAwait(false);
        }
        return await InvokeProvider().ConfigureAwait(false);

        async Task<object?> InvokeProvider()
        {
            call.Trace?.Record(export, id, name, "start");
            try
            {
                var value = Validate(await invoke(call, a, b).ConfigureAwait(false));
                call.Trace?.Record(export, id, name, "ok");
                return value;
            }
            catch (OperationCanceledException error) when (read && call.Token.IsCancellationRequested &&
                                                           error.CancellationToken == call.Token)
            {
                call.Trace?.Record(export, id, name, "canceled");
                throw;
            }
            catch (Exception error)
            {
                call.Trace?.Record(export, id, name, "failed");
                if (error is OperationCanceledException)
                    throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
                throw;
            }
        }
    });

    // A failing slot may feed several paths. Preserve the original failure once
    // per slot, including when two distinct providers throw the same exception.
    private sealed class Faults((int Slot, Exception Error)[] errors) : Exception
    {
        public (int Slot, Exception Error)[] Errors => errors;
    }

    private static async Task Join(Task<object?>[] inputs)
    {
        try { await Task.WhenAll((Task[])inputs).ConfigureAwait(false); }
        catch
        {
            var failures = inputs.Where(t => t.IsFaulted)
                .SelectMany(t => t.Exception!.InnerExceptions)
                .OfType<Faults>().SelectMany(f => f.Errors).DistinctBy(e => e.Slot).ToArray();
            if (failures.Length == 0) throw;
            throw new Faults(failures);
        }
    }

    // Called only during initialization of the generated private plan.
    public void Completions(int[] ids) => roots = [.. ids];

    public void OrderAll(int id, int[] previous)
    {
        int[] predecessors = [.. previous];
        var operation = steps[id];
        Install(id, async call =>
        {
            await Join([.. predecessors.Select(call.Get)]).ConfigureAwait(false);
            call.Token.ThrowIfCancellationRequested();
            return await operation(call).ConfigureAwait(false);
        });
    }

    public void Order(int id, int previous)
    {
        var operation = steps[id];
        Install(id, async call =>
        {
            await call.Get(previous).ConfigureAwait(false);
            call.Token.ThrowIfCancellationRequested();
            return await operation(call).ConfigureAwait(false);
        });
    }

    // A skipped node can satisfy a status edge. The verifier prohibits a
    // consumer from requesting its value outside the corresponding arm.
    public void Gate(int id, int[] guards, int[] after)
    {
        int[] conditions = [.. guards], prerequisites = [.. after];
        var operation = steps[id];
        Install(id, async call =>
        {
            foreach (int guard in conditions)
            {
                var predicate = (int)(await call.Get(Math.Abs(guard)).ConfigureAwait(false))!;
                if ((predicate != 0) != (guard > 0)) return null;
            }
            if (prerequisites.Length == 1) await call.Get(prerequisites[0]).ConfigureAwait(false);
            else if (prerequisites.Length > 1)
                await Join([.. prerequisites.Select(call.Get)]).ConfigureAwait(false);
            call.Token.ThrowIfCancellationRequested();
            return await operation(call).ConfigureAwait(false);
        });
    }

    private static T Validate<T>(T value)
    {
        object result = value switch
        {
            int i => i,
            string text => Library.Validate(text),
            byte[] bytes => Library.Validate(bytes),
            string[] lines => Library.Validate(lines),
            _ => throw new InvalidDataException("Invalid CLR callback result.")
        };
        return (T)result;
    }

    public static int Add(int a, int b) => unchecked(a + b);
    public static int Sub(int a, int b) => unchecked(a - b);
    public static int Mul(int a, int b) => unchecked(a * b);
    public static int Less(int a, int b) => a < b ? 1 : 0;
}
