// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using static Lifetimes.ScopedImport;

namespace Lifetimes;

internal static partial class Program
{
    private static async Task Main()
    {
        // A hung implementation fails the process. Time never opens a gate or proves ordering.
        await Task.Run(RunAsync).WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine("PASS import lifetime checks (including expected control violations)");
    }

    private static async Task RunAsync()
    {
        await InlineAsync();
        await DelayedAsync(taskOnly: true);
        await DelayedAsync(taskOnly: false);
        await CloseDuringRegistrationAsync();
        await ThrowingCallbackAsync();
        await ProviderFailureAsync();
        await ChildBeforeProviderAsync();
        await ChildFailureAsync(failSibling: false);
        await ChildFailureAsync(failSibling: true);
        await ConcurrentAdmissionAsync();
        await OutcomeMatrixAsync();
        await CancellationBoundaryAsync();
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Trace(string name, bool verbose = true)
    {
        private readonly ConcurrentQueue<string> events = new();

        internal void Log(string item) => events.Enqueue(item);

        internal async Task DependentAsync(Task permission)
        {
            await permission.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (permission.IsCompletedSuccessfully) Log("action");
            else Log("blocked");
        }

        internal void Pending(Invocation call, Task dependent)
        {
            Check(!call.Drain.IsCompleted && !dependent.IsCompleted && !events.Contains("action"),
                $"{name} settled or released a dependent before drain");
        }

        internal void Expect(params string[] expected)
        {
            var actual = events.ToArray();
            bool matches = actual.SequenceEqual(expected);
            if (verbose || !matches) Console.WriteLine($"{name} | {string.Join(" > ", actual)}");
            Check(matches, $"{name} expected {string.Join(" > ", expected)}");
        }
    }

    private static async Task InlineAsync()
    {
        var trace = new Trace("inline");
        var call = Start(register =>
        {
            Check(register(() =>
            {
                trace.Log("inline callback");
                return Task.CompletedTask;
            }), "Inline child rejected");
            trace.Log("return");
            return Task.FromResult(7);
        });

        Check(await call.Value == 7, "Wrong inline value");
        await call.Drain;
        trace.Log("drained");
        await trace.DependentAsync(call.Drain);
        trace.Expect("inline callback", "return", "drained", "action");
    }

    private static async Task DelayedAsync(bool taskOnly)
    {
        var trace = new Trace(taskOnly ? "control (expected violation)" : "scoped");
        var release = Gate();
        var provider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = Start(register =>
        {
            Check(register(async () =>
            {
                await release.Task;
                trace.Log("child");
            }), "Gated child rejected");
            return provider.Task;
        });

        Check(!call.Value.IsCompleted && !call.Drain.IsCompleted, "Published before provider completion");
        provider.SetResult(7);
        Check(await call.Value == 7 && !call.Drain.IsCompleted, "Expected early value before drain");
        trace.Log("value 7");
        var dependent = trace.DependentAsync(taskOnly ? provider.Task : call.Drain);
        if (taskOnly)
        {
            await dependent;
            Check(!call.Drain.IsCompleted, "Control missed the open child");
        }
        else
        {
            trace.Pending(call, dependent);
        }

        release.SetResult();
        await call.Drain;
        await dependent;
        if (taskOnly) trace.Expect("value 7", "action", "child");
        else trace.Expect("value 7", "child", "action");
    }

    private static async Task CloseDuringRegistrationAsync()
    {
        var trace = new Trace("close during registration");
        var provider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = Gate();
        var child = Gate();
        using var allowReturn = new ManualResetEventSlim();
        TryRegister register = null!;
        var call = Start(admit =>
        {
            register = admit;
            return provider.Task;
        });

        // Keep the intentionally blocked factory off the pool that must observe close.
        var registration = Task.Factory.StartNew(() => register(() =>
        {
            trace.Log("entered");
            entered.SetResult();
            allowReturn.Wait();
            trace.Log("returned child task");
            return child.Task;
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        void RejectLate()
        {
            Check(!register(() =>
            {
                trace.Log("illegal start");
                return Task.CompletedTask;
            }), "Late registration accepted");
            trace.Log("rejected");
        }

        await entered.Task;
        provider.SetResult(7);
        Check(await call.Value == 7, "Missing value at close");
        trace.Log("closed");
        var dependent = trace.DependentAsync(call.Drain);
        RejectLate();
        trace.Pending(call, dependent);
        allowReturn.Set();
        Check(await registration, "Lost admitted callback");
        trace.Pending(call, dependent);
        trace.Log("finish child");
        child.SetResult();
        await call.Drain;
        await dependent;
        RejectLate();
        trace.Expect("entered", "closed", "rejected", "returned child task", "finish child", "action", "rejected");
    }

    private static async Task ThrowingCallbackAsync()
    {
        var trace = new Trace("throwing callback");
        var fault = new InvalidOperationException("callback");
        var call = Start(register =>
        {
            Check(register(() =>
            {
                trace.Log("throw");
                throw fault;
            }), "Throwing callback was never admitted");
            return Task.FromResult(7);
        });

        Check(await call.Value == 7, "Callback throw erased value");
        trace.Log("value 7");
        await trace.DependentAsync(call.Drain);
        ExpectFaults(call.Drain, fault);
        trace.Expect("throw", "value 7", "blocked");
    }

    private static async Task ProviderFailureAsync()
    {
        var trace = new Trace("provider throw");
        var release = Gate();
        var fault = new InvalidOperationException("provider");
        var call = Start(register =>
        {
            Check(register(async () =>
            {
                await release.Task;
                trace.Log("child");
            }), "Child rejected before provider throw");
            trace.Log("throw");
            throw fault;
        });

        await ((Task)call.Value).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ExpectFaults(call.Value, fault);
        var dependent = trace.DependentAsync(call.Drain);
        trace.Pending(call, dependent);
        release.SetResult();
        await dependent;
        ExpectFaults(call.Drain, fault);
        trace.Expect("throw", "child", "blocked");
    }

    private static async Task ChildBeforeProviderAsync()
    {
        var trace = new Trace("child before provider");
        var provider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var childFault = new InvalidOperationException("child");
        var providerFault = new InvalidOperationException("provider");
        var call = Start(register =>
        {
            Check(register(() => Task.FromException(childFault)), "Child rejected");
            trace.Log("child failed");
            return provider.Task;
        });

        var dependent = trace.DependentAsync(call.Drain);
        trace.Pending(call, dependent);
        Check(!call.Value.IsCompleted, "Child determined provider value");
        trace.Log("provider failed");
        provider.SetException(providerFault);
        await dependent;
        ExpectFaults(call.Value, providerFault);
        ExpectFaults(call.Drain, childFault, providerFault);
        trace.Expect("child failed", "provider failed", "blocked");
    }

    private static async Task ChildFailureAsync(bool failSibling)
    {
        var trace = new Trace(failSibling ? "two failures" : "child failure");
        var first = Gate();
        var second = Gate();
        var a = new InvalidOperationException("first");
        var b = new InvalidOperationException("second");
        var call = Start(register =>
        {
            Check(register(() => first.Task) && register(() => second.Task), "Child rejected");
            return Task.FromResult(7);
        });

        Check(await call.Value == 7, "Missing early value");
        trace.Log("value 7");
        var dependent = trace.DependentAsync(call.Drain);
        trace.Pending(call, dependent);
        second.SetException(b);
        trace.Log("second failed");
        trace.Pending(call, dependent);
        trace.Log(failSibling ? "first failed" : "first finished");
        if (failSibling) first.SetException(a);
        else first.SetResult();
        await dependent;
        ExpectFaults(call.Drain, failSibling ? [a, b] : [b]);
        Check(await call.Value == 7, "Failure erased early value");
        trace.Expect("value 7", "second failed", failSibling ? "first failed" : "first finished", "blocked");
    }

    private static void ExpectFaults(Task task, params Exception[] expected)
    {
        var faults = task.Exception?.InnerExceptions;
        if (faults is not null && faults.Count == expected.Length && expected.All(faults.Contains)) return;
        var labels = string.Join(", ", expected.Select(e => e.Message));
        throw new InvalidOperationException(
            $"Expected exactly the original failures [{labels}], got {task.Status} with {faults?.Count ?? 0} faults");
    }
}
