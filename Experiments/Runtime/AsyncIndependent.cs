using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

/// <summary>Checked integer operation after two independent read occurrences.</summary>
public enum IndependentIntOperation { Add, Sub, Mul, Less, Div, Mod }

/// <summary>Export metadata installed once by a generated assembly.</summary>
public sealed record IndependentDescriptor(string Export, int LeftSlot, string LeftName,
    int RightSlot, string RightName, IndependentIntOperation Operation);

/// <summary>A bounded two-read execution path. Each provider is admitted once,
/// and both admitted tasks settle before the result or a failure is observed.</summary>
public static class AsyncIndependent
{
    // Existing emitted assemblies use this entry point. Keep its ABI and
    // delegate validation order; new assemblies use a shared descriptor.
    public static Task<int> Run(int leftInput, int rightInput,
        Func<int, CancellationToken, Task<int>> left,
        Func<int, CancellationToken, Task<int>> right,
        string export, int leftSlot, string leftName, int rightSlot, string rightName,
        IndependentIntOperation operation, CancellationToken token) =>
        RunDescriptor(leftInput, rightInput, left, right,
            new(export, leftSlot, leftName, rightSlot, rightName, operation), token);

    public static async Task<int> RunDescriptor(int leftInput, int rightInput,
        Func<int, CancellationToken, Task<int>> left,
        Func<int, CancellationToken, Task<int>> right,
        IndependentDescriptor descriptor, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(descriptor);
        token.ThrowIfCancellationRequested();
        var trace = CallbackTrace.Current;
        // The general frame has separate Result, Binary, Operands, Import and
        // InvokeProvider async scopes. An AsyncLocal restoration callback can
        // itself write another AsyncLocal or cancel the invocation. These
        // scopes are observable even when both providers complete at once.
        int result;
        try
        {
            var binary = Binary(leftInput, rightInput, left, right, descriptor, trace, token);
            result = await Claim(0, binary).ConfigureAwait(false);
        }
        catch (SlotFailures failures)
        {
            if (failures.Errors.Length == 1)
                ExceptionDispatchInfo.Throw(failures.Errors[0].Error);
            throw new AggregateException(failures.Errors.Select(f => f.Error));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static async Task<int> Binary(int leftInput, int rightInput,
        Func<int, CancellationToken, Task<int>> left,
        Func<int, CancellationToken, Task<int>> right,
        IndependentDescriptor descriptor, CallbackTrace? trace, CancellationToken token)
    {
        var (x, y) = await Operands(leftInput, rightInput, left, right,
            descriptor, trace, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return descriptor.Operation switch
        {
            IndependentIntOperation.Add => unchecked(x + y),
            IndependentIntOperation.Sub => unchecked(x - y),
            IndependentIntOperation.Mul => unchecked(x * y),
            IndependentIntOperation.Less => x < y ? 1 : 0,
            IndependentIntOperation.Div => Library.Div(x, y),
            IndependentIntOperation.Mod => Library.Mod(x, y),
            _ => throw new InvalidDataException("Unknown independent integer operation.")
        };
    }

    private static ValueTask<(int Left, int Right)> Operands(int leftInput, int rightInput,
        Func<int, CancellationToken, Task<int>> left,
        Func<int, CancellationToken, Task<int>> right,
        IndependentDescriptor descriptor, CallbackTrace? trace, CancellationToken token)
    {
        // Start supplies the original Operands context boundary. Only two
        // claimed tasks and the Join awaiter enter its suspended continuation.
        var activation = new OperandActivation(leftInput, rightInput, left, right,
            descriptor, trace, token);
        AsyncValueTaskMethodBuilder<int>.Create().Start(ref activation);
        return activation.Result;
    }

    // This stack-only initial state does not suspend. It admits both operands
    // and starts Join inside the same context that the old async method used.
    private struct OperandActivation(int leftInput, int rightInput,
        Func<int, CancellationToken, Task<int>> left,
        Func<int, CancellationToken, Task<int>> right,
        IndependentDescriptor descriptor, CallbackTrace? trace, CancellationToken token) : IAsyncStateMachine
    {
        internal ValueTask<(int Left, int Right)> Result;

        public void MoveNext()
        {
            try
            {
                // Claim in operand order before awaiting either, including
                // synchronous throws and failed tasks.
                var a = Claim(descriptor.LeftSlot, trace is null
                    ? AdmitUntraced(leftInput, left, token)
                    : Admit(leftInput, left, descriptor, false, trace, token));
                var b = Claim(descriptor.RightSlot, trace is null
                    ? AdmitUntraced(rightInput, right, token)
                    : Admit(rightInput, right, descriptor, true, trace, token));
                if (a.IsCompletedSuccessfully && b.IsCompletedSuccessfully)
                {
                    Result = new((a.Result, b.Result));
                    return;
                }
                var join = Join(a, b).ConfigureAwait(false).GetAwaiter();
                if (join.IsCompleted)
                {
                    join.GetResult();
                    Result = new((a.Result, b.Result));
                    return;
                }
                var continuation = new OperandContinuation(a, b, join);
                continuation.Suspend();
                Result = continuation.Task;
            }
            catch (Exception error)
            {
                var failed = AsyncValueTaskMethodBuilder<(int, int)>.Create();
                failed.SetException(error);
                Result = failed.Task;
            }
        }

        public readonly void SetStateMachine(IAsyncStateMachine stateMachine) =>
            throw new InvalidOperationException("Operand admission cannot suspend.");
    }

    private struct OperandContinuation(Task<int> left, Task<int> right,
        ConfiguredTaskAwaitable.ConfiguredTaskAwaiter join) : IAsyncStateMachine
    {
        private Task<int> left = left, right = right;
        private ConfiguredTaskAwaitable.ConfiguredTaskAwaiter join = join;
        private AsyncValueTaskMethodBuilder<(int Left, int Right)> builder =
            AsyncValueTaskMethodBuilder<(int, int)>.Create();

        internal readonly ValueTask<(int Left, int Right)> Task => builder.Task;

        internal void Suspend()
        {
            try { builder.AwaitUnsafeOnCompleted(ref join, ref this); }
            catch (Exception error) { builder.SetException(error); }
        }

        public void MoveNext()
        {
            (int Left, int Right) result;
            try
            {
                join.GetResult();
                result = (left.Result, right.Result);
            }
            catch (Exception error) { builder.SetException(error); return; }
            builder.SetResult(result);
        }

        public void SetStateMachine(IAsyncStateMachine stateMachine) => builder.SetStateMachine(stateMachine);
    }

    // Import's boundary restores provider-local ambient writes before the
    // sibling is admitted; InvokeProvider has its own inner boundary.
    private static async Task<int> Admit(int input,
        Func<int, CancellationToken, Task<int>> provider, IndependentDescriptor descriptor,
        bool right, CallbackTrace? trace, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return await Read(input, provider, descriptor, right, trace, token).ConfigureAwait(false);
    }

    // The ordinary no-trace route keeps Import and InvokeProvider as separate
    // async scopes while lifting no descriptor, side marker or trace state.
    private static async Task<int> AdmitUntraced(int input,
        Func<int, CancellationToken, Task<int>> provider, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return await ReadUntraced(input, provider, token).ConfigureAwait(false);
    }

    private static async Task<int> ReadUntraced(int input,
        Func<int, CancellationToken, Task<int>> provider, CancellationToken token)
    {
        try
        {
            var task = provider(input, token);
            return await AsyncFrame.Required(task).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            throw;
        }
        catch (Exception error)
        {
            if (error is OperationCanceledException)
                throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
            throw;
        }
    }

    // This boundary owns callback invocation, trace and settlement, including
    // a provider whose task was already completed when it returned.
    private static async Task<int> Read(int input,
        Func<int, CancellationToken, Task<int>> provider, IndependentDescriptor descriptor,
        bool right, CallbackTrace? trace, CancellationToken token)
    {
        int slot = right ? descriptor.RightSlot : descriptor.LeftSlot;
        string name = right ? descriptor.RightName : descriptor.LeftName;
        trace?.Record(descriptor.Export, slot, name, "start");
        try
        {
            var task = provider(input, token);
            int result = await AsyncFrame.Required(task).ConfigureAwait(false);
            trace?.Record(descriptor.Export, slot, name, "ok");
            return result;
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            trace?.Record(descriptor.Export, slot, name, "canceled");
            throw;
        }
        catch (Exception error)
        {
            trace?.Record(descriptor.Export, slot, name, "failed");
            if (error is OperationCanceledException)
                throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
            throw;
        }
    }

    private sealed class SlotFailures((int Slot, Exception Error)[] errors) : Exception
    {
        public (int Slot, Exception Error)[] Errors => errors;
    }

    private static Task<int> Claim(int id, Task<int> task) =>
        task.IsCompletedSuccessfully ? task : Capture(id, task);

    private static async Task<int> Capture(int id, Task<int> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch (Exception error) when (error is not (SlotFailures or OperationCanceledException))
        {
            throw new SlotFailures([(id, error)]);
        }
    }

    private static async Task Join(Task<int> left, Task<int> right)
    {
        try
        {
            // Both reads were admitted and retain their individual Claim and
            // Capture scopes. A successful task needs no join promise: keep
            // this Join async boundary while awaiting only the unsettled one.
            if (left.IsCompletedSuccessfully)
                await ((Task)right).ConfigureAwait(false);
            else if (right.IsCompletedSuccessfully)
                await ((Task)left).ConfigureAwait(false);
            else
                await Task.WhenAll((Task)left, right).ConfigureAwait(false);
        }
        catch
        {
            Task<int>[] inputs = [left, right];
            var failures = inputs.Where(task => task.IsFaulted)
                .SelectMany(task => task.Exception!.InnerExceptions)
                .OfType<SlotFailures>().SelectMany(faults => faults.Errors)
                .DistinctBy(error => error.Slot).ToArray();
            if (failures.Length == 0) throw;
            throw new SlotFailures(failures);
        }
    }
}
