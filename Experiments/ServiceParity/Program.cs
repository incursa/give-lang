// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace ServiceParity;

internal static class Program
{
    private delegate Task<int> Quote(int request, Provider gate, Provider read, Provider publish, CancellationToken token);
    private enum Mode
    {
        Success, PreCanceled, Throw, Fault, NullTask, Foreign, Unrequested, Cancel, CancelAfterReply,
        Pause, PauseFault, CancelWhilePaused, FaultAfterCancel
    }

    private sealed record Case(Mode Mode, int Stage = 0, int Request = 37, int Gate = 1, int Factor = 7);
    private static readonly string[] Imports = ["Authorize", "Lookup", "Publish"];
    private static readonly int[] Slots = [2, 3, 7];

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    // Independently bind the nine slots in MatchedNext/Service/Quote.msf.
    // Result and both required completions share a single invocation.
    private static Quote Reference()
    {
        var frame = new AsyncFrame(9);
        frame.Argument(1, 0);
        frame.BindReadOne<int, int>(2, 1, 1, "Quote", "Authorize");
        frame.BindReadOne<int, int>(3, 1, 2, "Quote", "Lookup");
        frame.Value(4, 12000);
        frame.Binary<int, int, int>(5, 4, 3, Library.Div);
        frame.Binary<int, int, int>(6, 5, 1, (a, b) => unchecked(a + b));
        frame.BindReadOne<int, int>(7, 6, 3, "Quote", "Publish");
        for (int id = 3; id <= 7; id++) frame.Gate(id, [2], []);
        frame.Value(8, -1);
        frame.Gate(8, [-2], []);
        frame.Select(9, 2, 7, 8);
        frame.Completions([9, 2, 7]);
        return (request, gate, read, publish, token) =>
            frame.Invoke<int>(9, [request, gate, read, publish], token);
    }

    private static IEnumerable<Case> Cases()
    {
        yield return new(Mode.Success);
        yield return new(Mode.Success, Gate: 0, Factor: 0);
        yield return new(Mode.Success, Gate: -1, Factor: -7);
        yield return new(Mode.Success, Request: int.MaxValue, Factor: 1);
        yield return new(Mode.Success, Request: int.MinValue, Factor: -1);
        yield return new(Mode.Success, Factor: 0);
        yield return new(Mode.PreCanceled);
        foreach (var mode in Enum.GetValues<Mode>().Except([Mode.Success, Mode.PreCanceled]))
            for (int stage = 1; stage <= 3; stage++) yield return new(mode, stage);
    }

    private static async Task<string> Observe(Quote quote, Case c, bool tracing)
    {
        using var caller = new CancellationTokenSource();
        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        if (c.Mode == Mode.PreCanceled) caller.Cancel();
        using var trace = tracing ? CallbackTrace.Begin() : null;
        var ambient = new AsyncLocal<int> { Value = 17 };
        var sentinel = new IOException("callback");
        var premature = new OperationCanceledException(caller.Token);
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<int> inputs = [];
        const int receipt = 4103;
        int[] replies = [c.Gate, c.Factor, receipt];

        Provider At(int stage) => (value, token) =>
        {
            Require(token == caller.Token && !token.IsCancellationRequested, "token substitution or late admission");
            Require(ambient.Value == 17 && stage == inputs.Count + 1, "provider context, sharing or order");
            ambient.Value = stage;
            inputs.Add(value);
            if (stage == c.Stage)
            {
                switch (c.Mode)
                {
                    case Mode.Throw: throw sentinel;
                    case Mode.Fault: return Task.FromException<int>(sentinel);
                    case Mode.NullTask: return null!;
                    case Mode.Foreign: return Task.FromCanceled<int>(foreign.Token);
                    case Mode.Unrequested: return Task.FromException<int>(premature);
                    case Mode.Cancel: caller.Cancel(); return Task.FromCanceled<int>(token);
                    case Mode.CancelAfterReply: caller.Cancel(); break;
                    default: return held.Task;
                }
            }
            return Task.FromResult(replies[stage - 1]);
        };

        var task = quote(c.Request, At(1), At(2), At(3), caller.Token);
        if (c.Mode is Mode.Pause or Mode.PauseFault or Mode.CancelWhilePaused or Mode.FaultAfterCancel)
        {
            Require(!task.IsCompleted && inputs.Count == c.Stage, "premature completion or admission");
            if (trace != null)
                Require(trace.Snapshot().Last() is { Phase: "start" } e && e.Slot == Slots[c.Stage - 1], "pending trace");
            if (c.Mode is Mode.CancelWhilePaused or Mode.FaultAfterCancel) caller.Cancel();
            Require(!task.IsCompleted, "abandoned admitted provider");
            if (c.Mode is Mode.PauseFault or Mode.FaultAfterCancel) held.SetException(sentinel);
            else held.SetResult(replies[c.Stage - 1]);
        }
        else Require(task.IsCompleted, "completed callback unexpectedly suspended");

        int? result = null;
        Exception? error = null;
        try { result = await task; }
        catch (Exception e) { error = e; }

        int count = c.Mode switch
        {
            Mode.PreCanceled => 0,
            Mode.Success or Mode.Pause => c.Gate == 0 ? 1 : c.Factor == 0 ? 2 : 3,
            _ => c.Stage
        };
        int[] expected = [c.Request, c.Request, c.Factor == 0 ? 0 : unchecked(12000 / c.Factor + c.Request)];
        Require(ambient.Value == 17 && inputs.SequenceEqual(expected.Take(count)), $"callback prefix {c}");
        bool valid = c.Mode switch
        {
            Mode.Throw or Mode.Fault or Mode.PauseFault or Mode.FaultAfterCancel => ReferenceEquals(error, sentinel),
            Mode.Foreign => error is InvalidDataException { InnerException: OperationCanceledException other } &&
                            other.CancellationToken == foreign.Token,
            Mode.Unrequested => error is InvalidDataException && ReferenceEquals(error.InnerException, premature),
            Mode.NullTask => error is InvalidDataException && error.Message.Contains("null task", StringComparison.Ordinal),
            Mode.Cancel or Mode.PreCanceled or Mode.CancelAfterReply or Mode.CancelWhilePaused =>
                task.IsCanceled && error is OperationCanceledException stop && stop.CancellationToken == caller.Token,
            _ when count == 2 => error is InvalidDataException { Message: "division by zero" },
            _ => result == (count == 1 ? -1 : receipt)
        };
        Require(valid, $"wrong outcome {c} {result} {error}");
        var events = trace?.Snapshot();
        if (events != null)
        {
            List<CallbackEvent> wanted = [];
            for (int i = 0; i < count; i++)
            {
                string phase = i + 1 != c.Stage ? "ok" : c.Mode switch
                {
                    Mode.Cancel => "canceled",
                    Mode.Pause or Mode.CancelWhilePaused or Mode.CancelAfterReply => "ok",
                    _ => "failed"
                };
                wanted.Add(new(2 * i + 1, "Quote", Slots[i], Imports[i], "start"));
                wanted.Add(new(2 * i + 2, "Quote", Slots[i], Imports[i], phase));
            }
            Require(events.SequenceEqual(wanted), $"callback trace {c}");
        }
        return JsonSerializer.Serialize(new { mode = c.Mode.ToString(), c.Stage, c.Request, c.Gate, c.Factor,
            inputs, result, status = task.Status.ToString(), error = error?.GetType().Name, events });
    }

    private static async Task Isolation(Quote quote)
    {
        // Same arguments and delegates, but the second request must neither
        // join the pending read nor publish on behalf of the first.
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int gates = 0, reads = 0, receipts = 0;
        Task<int> Gate(int _, CancellationToken token) => Task.FromResult(++gates);
        Task<int> Read(int _, CancellationToken token) => ++reads == 1 ? held.Task : Task.FromResult(4);
        Task<int> Publish(int amount, CancellationToken token)
        {
            Require(amount == 3037, "wrong second amount");
            return Task.FromResult(++receipts);
        }

        using var outer = CallbackTrace.Begin();
        var first = quote(37, Gate, Read, Publish, default);
        using (var inner = CallbackTrace.Begin())
        {
            var second = quote(37, Gate, Read, Publish, default);
            Require(second.IsCompleted && !first.IsCompleted, "shared request");
            Require(await second == 1, "wrong second receipt");
            Require(inner.Snapshot() is [_, _, _, _, _, { Slot: 7, Phase: "ok" }], "second trace");
        }
        var sentinel = new IOException("late read");
        held.SetException(sentinel);
        try { await first; throw new InvalidDataException("lost first failure"); }
        catch (IOException e) when (ReferenceEquals(e, sentinel)) { }
        Require(gates == 2 && reads == 2 && receipts == 1 &&
                outer.Snapshot() is [_, _, _, { Slot: 3, Phase: "failed" }], "crossed requests");
    }

    private static void Binding()
    {
        // Validate dormant delegates synchronously even before cancellation.
        int calls = 0;
        Provider gate = (_, _) => { calls++; return Task.FromResult(0); };
        for (int i = 0; i < 3; i++)
        {
            Provider[] providers = [gate, gate, gate];
            providers[i] = null!;
            try
            {
                _ = Quoting.Service.Quote(1, providers[0], providers[1], providers[2], new CancellationToken(true));
                throw new InvalidDataException("missing synchronous argument check");
            }
            catch (ArgumentNullException error) when (error.ParamName == Imports[i]) { }
        }
        Require(calls == 0, "provider invoked during binding");
    }

    public static async Task Main(string[] args)
    {
        using var api = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "api.json")));
        void Pin(Type type, string key)
        {
            var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(type.Assembly.Location)));
            Require(api.RootElement.GetProperty(key).GetString() == digest, $"mismatched {key}");
            Console.Error.WriteLine($"{key} {digest}");
        }
        Pin(typeof(Quoting.Service), "assemblySha256");
        Pin(typeof(AsyncFrame), "runtimeSha256");
        if (args is ["--lifetime"])
        {
            Environment.ExitCode = LifetimeChecks.Run();
            return;
        }
        if (args is ["--transfer"])
        {
            Environment.ExitCode = TransferChecks.Run();
            return;
        }
        Binding();
        await BoundaryChecks.Run();
        var reference = Reference();
        await Isolation(reference);
        await Isolation(Quoting.Service.Quote);
        foreach (var c in Cases())
        foreach (bool trace in new[] { false, true })
        {
            string expected = await Observe(reference, c, trace);
            string actual = await Observe(Quoting.Service.Quote, c, trace);
            Require(actual == expected, $"frame mismatch {c}\n{expected}\n{actual}");
            Console.WriteLine(actual);
        }
    }
}
