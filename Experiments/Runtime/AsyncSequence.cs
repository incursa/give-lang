// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>Generated integer exports whose active operations form one dependency
/// chain. A true return requests exactly one await. On resumption value holds
/// that provider's answer. A false return supplies the export result.</summary>
public interface IAsyncSequence
{
    bool Advance(AsyncSequence call, ref int value, out ValueTask<int> pending);
}

/// <summary>Typed, single-owner continuation for an export verified by the emitter.
/// Each invocation owns its value state. A suspended call retains that state
/// in the async method builder and has no sibling to admit or drain.</summary>
public readonly partial struct AsyncSequence
{
    private readonly CancellationToken token;
    private readonly CallbackTrace? trace;
    private readonly string export;

    private AsyncSequence(string export, CancellationToken token, CallbackTrace? trace) =>
        (this.export, this.token, this.trace) = (export, token, trace);

    /// <summary>The tracing decision for one generated invocation. Taking a
    /// snapshot does not grant access to the recorder or its lifetime.</summary>
    public readonly struct Observation
    {
        internal Observation(CallbackTrace? recorder) => Recorder = recorder;
        internal CallbackTrace? Recorder { get; }
        public bool IsEnabled => Recorder != null;
    }

    public static Observation CurrentTrace => new(CallbackTrace.Current);

    public static Task<int> Run<T>(T state, string export, CancellationToken token)
        where T : struct, IAsyncSequence => RunTraced(state, export, token, CurrentTrace);

    public static async Task<int> RunTraced<T>(T state, string export,
        CancellationToken token, Observation observation) where T : struct, IAsyncSequence
    {
        token.ThrowIfCancellationRequested();
        var call = new AsyncSequence(export, token, observation.Recorder);
        int value = 0;
        while (state.Advance(call, ref value, out var pending))
            value = pending.IsCompletedSuccessfully ? pending.Result :
                await pending.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return value;
    }

    /// <summary>Entry for an emitted sequence when no observer was active.
    /// Tracing decisions and metadata do not cross the suspension.</summary>
    public static async Task<int> RunUntraced<T>(T state, CancellationToken token)
        where T : struct, IUntracedSequence
    {
        token.ThrowIfCancellationRequested();
        int value = 0;
        while (state.AdvanceUntraced(token, ref value, out var pending))
            value = pending.IsCompletedSuccessfully ? pending.Result :
                await pending.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return value;
    }

    public void Check() => token.ThrowIfCancellationRequested();

    public ValueTask<int> ReadOne(Func<int, CancellationToken, Task<int>> read, int x,
        int slot, string name) => Invoke(read, null, x, 0, slot, name);

    public ValueTask<int> ReadTwo(Func<int, int, CancellationToken, Task<int>> read, int x, int y,
        int slot, string name) => Invoke(null, read, x, y, slot, name);

    // A separate async boundary isolates synchronous provider changes to
    // ExecutionContext, including on the completed-task path. Await the
    // admitted provider to settlement even if cancellation was requested.
    private async ValueTask<int> Invoke(Func<int, CancellationToken, Task<int>>? one,
        Func<int, int, CancellationToken, Task<int>>? two, int x, int y, int slot, string name)
    {
        token.ThrowIfCancellationRequested();
        trace?.Record(export, slot, name, "start");
        try
        {
            var task = one != null ? one(x, token) : two!(x, y, token);
            if (task == null) throw new InvalidDataException("A CLR read returned a null task.");
            int result = task.IsCompletedSuccessfully ? task.Result :
                await task.ConfigureAwait(false);
            trace?.Record(export, slot, name, "ok");
            return result;
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            trace?.Record(export, slot, name, "canceled");
            throw;
        }
        catch (Exception error)
        {
            trace?.Record(export, slot, name, "failed");
            if (error is OperationCanceledException)
                throw new InvalidDataException("Callback cancellation did not match the invocation.", error);
            throw;
        }
    }
}
