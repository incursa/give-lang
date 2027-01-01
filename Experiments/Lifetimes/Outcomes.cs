// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Lifetimes.ScopedImport;

namespace Lifetimes;

internal static partial class Program
{
    private enum Outcome { Success, Canceled, Faulted }

    private static async Task OutcomeMatrixAsync()
    {
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        var outcomes = Enum.GetValues<Outcome>();
        int success = 0, canceled = 0, faulted = 0;
        foreach (var provider in outcomes)
        foreach (var left in outcomes)
        foreach (var right in outcomes)
        foreach (var order in orders)
        {
            var drain = await CheckOrderAsync([provider, left, right], order);
            if (drain == TaskStatus.Faulted) faulted++;
            else if (drain == TaskStatus.Canceled) canceled++;
            else success++;
        }

        // Per order, one all-success triple and seven other fault-free triples out of 27.
        Check((success, canceled, faulted) == (6, 42, 114), "Incomplete terminal-state coverage");
        Console.WriteLine($"162 terminal orders | {success} successful, {canceled} canceled, {faulted} faulted");
    }

    private static async Task<TaskStatus> CheckOrderAsync(Outcome[] outcomes, int[] order)
    {
        var name = $"provider,left,right={string.Join(',', outcomes)} order={string.Join(',', order)}";
        var trace = new Trace(name, verbose: false);
        var gates = outcomes.Select(_ => new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var faults = Enumerable.Range(0, 3).Select(i => new InvalidOperationException($"{name} at {i}")).ToArray();
        TryRegister register = null!;
        var call = Start(admit =>
        {
            register = admit;
            Check(admit(() => gates[1].Task) && admit(() => gates[2].Task), name);
            return gates[0].Task;
        });

        var dependent = trace.DependentAsync(call.Drain);
        foreach (int i in order)
        {
            trace.Pending(call, dependent);
            Check(call.Value.IsCompleted == gates[0].Task.IsCompleted, $"Premature or missing value in {name}");
            switch (outcomes[i])
            {
                case Outcome.Success: gates[i].SetResult(7); break;
                case Outcome.Canceled: gates[i].SetCanceled(); break;
                case Outcome.Faulted: gates[i].SetException(faults[i]); break;
            }

            if (i != 0) continue;
            await ((Task)call.Value).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Check(call.Value.Status == gates[0].Task.Status, $"Wrong provider outcome in {name}");
            Check(!register(() =>
            {
                trace.Log("illegal start");
                return Task.CompletedTask;
            }), $"Admission after provider termination in {name}");
        }

        await dependent;
        if (outcomes[0] == Outcome.Success) Check(await call.Value == 7, name);
        if (outcomes[0] == Outcome.Faulted) ExpectFaults(call.Value, faults[0]);

        var expectedFaults = faults.Where((_, i) => outcomes[i] == Outcome.Faulted).ToArray();
        if (expectedFaults.Length != 0) ExpectFaults(call.Drain, expectedFaults);
        else if (outcomes.Contains(Outcome.Canceled)) Check(call.Drain.IsCanceled, name);
        else Check(call.Drain.IsCompletedSuccessfully, name);
        trace.Expect(outcomes.All(o => o == Outcome.Success) ? "action" : "blocked");
        return call.Drain.Status;
    }

    private static async Task CancellationBoundaryAsync()
    {
        var trace = new Trace("cancellation");
        var canceled = Gate();
        var sibling = Gate();
        var call = Start(register =>
        {
            Check(register(() => canceled.Task) && register(() => sibling.Task), "Missing cancellation child");
            return Task.FromResult(7);
        });

        var dependent = trace.DependentAsync(call.Drain);
        trace.Log("cancel");
        canceled.SetCanceled();
        trace.Pending(call, dependent);
        Check(!sibling.Task.IsCompleted, "Sibling was canceled");
        trace.Log("finish sibling");
        sibling.SetResult();
        await dependent;
        Check(call.Drain.IsCanceled && await call.Value == 7, "Cancellation erased publication or became success");
        trace.Expect("cancel", "finish sibling", "blocked");

        // Deliberate defect: a canceled task is terminal and has no fault.
        var control = new Trace("nonfaulted control (expected violation)");
        control.Log("drain canceled");
        if (call.Drain.IsCompleted && !call.Drain.IsFaulted) control.Log("action");
        control.Expect("drain canceled", "action");

        // The adapter captures a synchronous throw as a fault, even for this exception type.
        var thrown = new OperationCanceledException("synchronous throw");
        var throwing = Start(register =>
        {
            Check(register(() => throw thrown), "Throwing child rejected");
            return Task.FromResult(7);
        });
        var sync = new Trace("synchronous OperationCanceledException");
        await sync.DependentAsync(throwing.Drain);
        ExpectFaults(throwing.Drain, thrown);
        sync.Expect("blocked");
    }
}
