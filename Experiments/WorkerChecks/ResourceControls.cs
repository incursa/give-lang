// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

internal static partial class Program
{
    private static async Task ResourceControls()
    {
        await WithdrawBeforeNotification(exclusive: false);
        await WithdrawBeforeNotification(exclusive: true);
        Console.WriteLine("PASS queued withdrawal, independent progress and receiver cleanup");
        await BindingGroups();
        await QueuedBinding();
        Console.WriteLine("PASS resource groups, dormant validation and queued provider identity");
        await InstalledEdges(ordered: false);
        await InstalledEdges(ordered: true);
        Console.WriteLine("PASS independent value, shared calculation, guards and required completions");
    }

    // A ready price can be computed while validation waits. It cannot
    // authorize the save, or let the result escape its completion roots.
    private static async Task InstalledEdges(bool ordered)
    {
        int computations = 0, checks = 0, saves = 0, skippedStarts = 0;
        var frame = new AsyncFrame(5);
        frame.Value(1, 21);
        frame.Unary<int, int>(2, 1, n => { computations++; return 2 * n; });
        frame.BindReadOne<int, int>(3, 1, 0, "Order", "Check");
        frame.ReadOne<int, int>(4, 2, (price, _) =>
        {
            Check(price == 42, "Wrong shared price");
            return Task.FromResult(++saves);
        }, "Order", "Save");
        frame.ReadOne<int, int>(5, 1, (_, _) => Task.FromResult(++skippedStarts), "Order", "Spare");
        int[] required = [3], guards = [-1], roots = [4, 5, 2];
        if (ordered) frame.OrderAll(4, required);
        else frame.Gate(4, [], required);
        frame.Gate(5, guards, []);
        frame.Completions(roots);

        // Reuse the builder's scratch arrays after installing the plan.
        required[0] = 1;
        guards[0] = 1;
        Array.Fill(roots, 2);
        foreach (bool fail in new[] { true, false })
        {
            var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<int, CancellationToken, Task<int>> validate = (_, _) => { checks++; return reply.Task; };
            var result = frame.Invoke<int>(2, [validate], default);
            try
            {
                Check(!result.IsCompleted && checks == (fail ? 1 : 2) && computations == checks &&
                    saves == 0 && skippedStarts == 0, "Lost readiness, guard or permission edge");
                if (fail)
                {
                    var error = new IOException("validation");
                    reply.SetException(error);
                    try { await result.WaitAsync(Limit); throw new Exception("Ignored validation failure"); }
                    catch (IOException observed) when (observed == error) { }
                    Check(saves == 0, "Save crossed failed validation");
                }
                else
                {
                    reply.SetResult(1);
                    Check(await result.WaitAsync(Limit) == 42 && saves == 1 && computations == 2 &&
                        skippedStarts == 0, "Missed save, repeated calculation or dormant callback");
                }
            }
            finally { reply.TrySetResult(1); await Drain(result); }
        }
    }

    private static async Task QueuedBinding()
    {
        var scope = new ResourceScope();
        var finish = Gate();
        var owner = scope.RunExclusiveAsync(_ => finish.Task);
        var frame = new AsyncFrame(2);
        frame.Value(1, 10);
        frame.BindResource(0, "ledger", ["stock"]);
        frame.BindGroupedOne<int, int>(2, 1, 0, "Order", "Save");
        int calls = 0, replaced = 0;
        object[] args = [scope.Bind<int, int>(["stock"], (n, _) => Task.FromResult(n + ++calls))];
        var save = frame.Invoke<int>(2, args, default);
        try
        {
            Check(scope.Waiting == 1 && calls == 0, "Save crossed an active owner");
            args[0] = new ResourceScope().Bind<int, int>(["other"], (_, _) => Task.FromResult(++replaced));
            finish.SetResult(0);
            Check(await save.WaitAsync(Limit) == 11 && calls == 1 && replaced == 0 && scope.Waiting == 0,
                "Queued save used a different method from the admitted claim");
        }
        finally
        {
            finish.TrySetResult(0);
            await Drain(Task.WhenAll(owner, save));
        }
    }

    private static async Task BindingGroups()
    {
        var scope = new ResourceScope();
        int starts = 0;
        var save = scope.Bind<int, int>(["price", "stock"], (n, _) => Task.FromResult(n + ++starts));
        var wrong = scope.Bind<int, int>(["price", "other"], (n, _) => Task.FromResult(n + ++starts));
        string[] groups = ["stock", "price"];
        var frame = new AsyncFrame(2);
        frame.Value(1, 10);
        frame.BindResource(0, "ledger", groups);
        frame.BindGroupedOne<int, int>(2, 1, 0, "Order", "Save");
        groups[0] = "other";

        // Even a dormant callback must match the original receiver contract.
        try
        {
            await frame.Invoke<int>(1, [wrong], default);
            throw new InvalidOperationException("A caller changed the installed group set");
        }
        catch (ArgumentException) { }
        try
        {
            var duplicate = new AsyncFrame(1);
            duplicate.Value(1, 10);
            duplicate.BindResource(0, "ledger", ["price", "price"]);
            await duplicate.Invoke<int>(1, [save], default);
            throw new InvalidOperationException("Duplicate groups hid a missing group");
        }
        catch (ArgumentException) { }
        Check(await frame.Invoke<int>(1, [save], default) == 10 && starts == 0 &&
            await frame.Invoke<int>(2, [save], default) == 11 && starts == 1,
            "Dormant dispatch or valid reordered groups refused");
    }

    // Cancellation callbacks run in reverse registration order. Submit work
    // after withdrawal is visible but before the queued wait gets notified.
    private static async Task WithdrawBeforeNotification(bool exclusive)
    {
        var scope = new ResourceScope();
        using var stop = new CancellationTokenSource();
        var finish = Gate();
        var owner = scope.RunAsync(["stock"], _ => finish.Task);
        int starts = 0;
        Task<int> Withdrawn(CancellationToken _) => Task.FromResult(++starts);
        var queued = exclusive ? scope.RunExclusiveAsync(Withdrawn, stop.Token)
            : scope.RunAsync(["stock", "price"], Withdrawn, stop.Token);
        var same = scope.RunAsync(["stock"], _ => Task.FromResult(11));
        Task<int>? independent = null;
        bool ready = false;
        using var probe = stop.Token.Register(() =>
        {
            independent = scope.RunAsync(["price"], _ => Task.FromResult(7));
            ready = independent.IsCompletedSuccessfully && scope.Waiting == 1;
        });
        try
        {
            Check(scope.Waiting == 2 && !queued.IsCompleted && !same.IsCompleted, "Missing receiver conflict");
            stop.Cancel();
            await Canceled(queued, stop.Token);
            Check(ready && await independent!.WaitAsync(Limit) == 7 && starts == 0,
                $"Withdrawn {(exclusive ? "exclusive" : "compound")} request blocked a free group");
            Check(scope.Waiting == 1 && !owner.IsCompleted && !same.IsCompleted,
                "Withdrawal released another request's active claim");
            finish.SetResult(3);
            Check((int)await owner.WaitAsync(Limit) == 3 && await same.WaitAsync(Limit) == 11 &&
                scope.Waiting == 0, "Receiver did not drain");
            Check(await scope.RunExclusiveAsync(_ => Task.FromResult(5)).WaitAsync(Limit) == 5,
                "Receiver retained an expired claim");
        }
        finally
        {
            finish.TrySetResult(3);
            await Drain(Task.WhenAll(owner, queued, same, independent ?? Task.CompletedTask));
        }
    }
}
