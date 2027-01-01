// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Lifetimes.ScopedImport;

namespace Lifetimes;

internal static partial class Program
{
    private static async Task ConcurrentAdmissionAsync()
    {
        // Make every outer and nested child the last outstanding obligation in turn.
        for (int last = 0; last < 4; last++) await NestedAsync(last);
        // Distinct failures also expose an omitted slot if its completion continuation ran late.
        await NestedAsync(last: 3, failAll: true);
        await ContendedCloseAsync();
    }

    private static async Task NestedAsync(int last, bool failAll = false)
    {
        var trace = new Trace(failAll ? "four nested faults" : $"nested last={last}");
        var provider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        TryRegister register = null!;
        var call = Start(admit =>
        {
            register = admit;
            return provider.Task;
        });
        var dependent = trace.DependentAsync(call.Drain);
        var entered = new[] { Gate(), Gate() };
        var children = new[] { Gate(), Gate(), Gate(), Gate() };
        var faults = children.Select((_, i) => new InvalidOperationException($"child {i}")).ToArray();
        void Finish(int i)
        {
            if (failAll) children[i].SetException(faults[i]);
            else children[i].SetResult();
        }
        using var resume = new ManualResetEventSlim();

        // Both synchronous factories stay on their stacks across close. Each calls back into
        // the same registrar once on each side of close. Neither can hold the admission lock.
        Task<bool> Worker(int i) => Task.Factory.StartNew(() => register(() =>
        {
            bool nested = register(() => children[i + 2].Task);
            entered[i].SetResult();
            resume.Wait();
            Check(nested, "Nested registration before close rejected");
            Check(!register(() =>
            {
                trace.Log("illegal start");
                return Task.CompletedTask;
            }), "An outer reservation allowed a late nested registration");
            return children[i].Task;
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var workers = new[] { Worker(0), Worker(1) };
        try
        {
            await Task.WhenAll(entered.Select(gate => gate.Task));
            trace.Log("two factories entered");
            provider.SetResult(7);
            Check(await call.Value == 7, "Concurrent registrations delayed publication");
            trace.Log("closed");
            trace.Pending(call, dependent);
        }
        finally
        {
            resume.Set();
        }

        Check((await Task.WhenAll(workers)).All(admitted => admitted), "Lost outer admission");
        trace.Log("two late attempts rejected");
        for (int i = 0; i < children.Length; i++)
        {
            if (i == last) continue;
            Finish(i);
            trace.Pending(call, dependent);
        }

        if (last == 3 && !failAll)
        {
            // A join over only the top-level tasks loses an admitted nested child.
            var control = new Trace("outer-only control (expected violation)");
            await control.DependentAsync(Task.WhenAll(children[0].Task, children[1].Task));
            trace.Pending(call, dependent);
            Check(!children[last].Task.IsCompleted, "Control lost the nested witness");
            control.Log("nested still pending");
            control.Expect("action", "nested still pending");
        }

        trace.Log("finish last");
        Finish(last);
        await dependent;
        if (failAll) ExpectFaults(call.Drain, faults);
        else await call.Drain;
        trace.Expect("two factories entered", "closed", "two late attempts rejected", "finish last",
            failAll ? "blocked" : "action");
    }

    private static async Task ContendedCloseAsync()
    {
        var trace = new Trace("contended close", verbose: false);
        var provider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var anchor = Gate();
        TryRegister register = null!;
        var call = Start(admit =>
        {
            register = admit;
            Check(admit(() => anchor.Task), "Anchor rejected");
            return provider.Task;
        });
        var dependent = trace.DependentAsync(call.Drain);

        // The same gate enables both sides. The oracle must hold for any lock winner.
        var go = Gate();
        var starts = new int[4];
        var faults = starts.Select((_, i) => new InvalidOperationException($"contender {i}")).ToArray();
        async Task<bool> CompeteAsync(int i)
        {
            await go.Task;
            return register(() =>
            {
                Interlocked.Increment(ref starts[i]);
                return Task.FromException(faults[i]);
            });
        }
        async Task CloseAsync()
        {
            await go.Task;
            provider.SetResult(7);
        }

        var closer = CloseAsync();
        var contenders = Enumerable.Range(0, starts.Length).Select(CompeteAsync).ToArray();
        go.SetResult();
        await closer;
        var admitted = await Task.WhenAll(contenders);
        Check(await call.Value == 7, "Contested close lost publication");
        for (int i = 0; i < starts.Length; i++)
            Check(starts[i] == (admitted[i] ? 1 : 0), $"Admission and invocation disagree for {i}");
        trace.Pending(call, dependent);
        trace.Log("release anchor");
        anchor.SetResult();
        await dependent;
        var expected = faults.Where((_, i) => admitted[i]).ToArray();
        if (expected.Length == 0) Check(call.Drain.IsCompletedSuccessfully, "Rejected contender affected drain");
        else ExpectFaults(call.Drain, expected);
        // Retain the same printed summary across legal winners.
        trace.Expect("release anchor", expected.Length == 0 ? "action" : "blocked");
        Console.WriteLine("contended close | four decisions matched starts and drain");
    }
}
