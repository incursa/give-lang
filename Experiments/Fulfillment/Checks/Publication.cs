// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Fulfillment;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Program
{
    private static async Task Blocked(Task task, BlockReason reason)
    {
        var error = await Expect<OrderBlockedException>(task);
        Check(error.Reason == reason, $"Expected {reason}, got {error.Reason}.");
    }

    private static async Task Publications(EntryPackage app)
    {
        foreach (bool reference in new[] { true, false })
        {
            foreach (bool cancel in new[] { false, true })
            {
                var applied = await Uncertain(app, reference, true, cancel);
                var dropped = await Uncertain(app, reference, false, cancel);
                Check(applied.SequenceEqual(dropped), "The two unknown results should be indistinguishable.");
            }
            await Contention(app, reference);
            await Validate(app, reference);
        }
    }

    private static async Task<IReadOnlyList<AsyncEntryLog.Event>> Uncertain(EntryPackage app, bool reference,
        bool applied, bool cancel)
    {
        var log = new AsyncEntryLog();
        using var caller = new CancellationTokenSource();
        var sent = Hold<long>();
        var lookup = Hold<Receipt?>();
        var attempted = new Order(17, 7, 3, 27);
        var original = new Receipt(attempted, 109);
        Receipt? atSupplier = null;
        int stock = 5, price = 9, reads = 0, writes = 0, queries = 0;
        var service = new OrderService(app,
            (_, _) => { reads++; return Task.FromResult(stock); },
            (_, _) => { reads++; return Task.FromResult(price); },
            (order, _) =>
            {
                writes++;
                Check(order == attempted, "Incorrect charge admitted.");
                if (applied) atSupplier = original;
                return sent.Task;
            },
            (id, _) => { queries++; Check(id == 17, "Reconciliation key"); return lookup.Task; },
            capacity: 1);
        var input = Frame();
        var work = service.SubmitAsync(input, reference, caller.Token, log);
        Array.Clear(input);
        Check(!work.IsCompleted && service.Status(17) == new OrderStatus(Publication.Publishing, attempted),
            "Record the original payload before dispatch.");
        await Blocked(service.SubmitAsync(Frame(), reference), BlockReason.InProgress);
        await Blocked(service.SubmitAsync(Frame(sku: 9), reference), BlockReason.DifferentOrder);
        await Blocked(service.ReconcileAsync(17), BlockReason.InProgress);
        if (cancel)
        {
            caller.Cancel();
            Check(!work.IsCompleted && !log.Read().Finished, "Cancellation escaped a held publication.");
        }
        sent.SetException(new IOException("Acknowledgement unavailable."));
        if (cancel)
        {
            var stop = await Expect<OperationCanceledException>(work);
            Check(stop.CancellationToken == caller.Token, "Lost the caller token.");
        }
        else await Expect<IOException>(work);
        var unknown = new OrderStatus(Publication.Unknown, attempted);
        var final = log.Read();
        Check(final.Finished && !final.Truncated && service.Status(17) == unknown, "Uncertain publication");
        stock = 0;
        price = 200;
        await Blocked(service.SubmitAsync(Frame(), reference), BlockReason.MissingReceipt);
        await Blocked(service.SubmitAsync(Frame(units: 1), reference), BlockReason.DifferentOrder);
        await Blocked(service.SubmitAsync(Frame(99), reference), BlockReason.JournalFull);
        Check(service.Status(99).State == Publication.Absent && reads == 2 && writes == 1 && queries == 0,
            "Requote, eviction or silent retry after lost acknowledgement.");

        var pending = service.ReconcileAsync(17);
        Check(!pending.IsCompleted && service.Status(17) == unknown, "Lookup made an early decision.");
        await Blocked(service.SubmitAsync(Frame(), reference), BlockReason.InProgress);
        await Blocked(service.ReconcileAsync(17), BlockReason.InProgress);
        lookup.SetException(new IOException("Ledger offline."));
        await Expect<IOException>(pending);
        foreach (var bad in new Receipt[] {
            original with { Number = 0 }, original with { Number = -1 },
            new(attempted with { Id = 18 }, 109), new(attempted with { Units = 4 }, 109),
            new(attempted with { Sku = 9 }, 109), new(attempted with { Charge = 28 }, 109) })
        {
            lookup = Hold<Receipt?>();
            lookup.SetResult(bad);
            await Expect<InvalidDataException>(service.ReconcileAsync(17));
            Check(service.Status(17) == unknown, "Unrelated receipt was trusted.");
        }
        lookup = Hold<Receipt?>();
        lookup.SetResult(atSupplier);
        var reconciled = await service.ReconcileAsync(17);
        if (applied)
        {
            Check(reconciled == new OrderStatus(Publication.Confirmed, attempted, 109), "Committed write lost.");
            Check(await service.SubmitAsync(Frame(), reference) == 109, "Original receipt lost on duplicate.");
            Check(await service.ReconcileAsync(17) == reconciled, "Confirmed result changed.");
        }
        else
        {
            Check(reconciled == unknown, "A missing receipt is inconclusive.");
            await Blocked(service.SubmitAsync(Frame(), reference), BlockReason.MissingReceipt);
        }
        await Blocked(service.SubmitAsync(Frame(units: 5), reference), BlockReason.DifferentOrder);
        Check(reads == 2 && writes == 1 && queries == 8, "Unexpected callbacks after reconciliation.");
        return final.Events;
    }

    private static async Task Contention(EntryPackage app, bool reference)
    {
        using var active = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var held = Hold<long>();
        var writes = new List<long>();
        int reads = 0;
        var service = new OrderService(app,
            (_, _) => { reads++; return Task.FromResult(5); },
            (_, _) => { reads++; return Task.FromResult(0); },
            (order, _) =>
            {
                writes.Add(order.Id);
                return order.Id == 17 ? held.Task : Task.FromResult(114L);
            }, (_, _) => throw new InvalidOperationException("Unexpected lookup."));
        var first = service.SubmitAsync(Frame(), reference, active.Token);
        var withdrawn = service.SubmitAsync(Frame(18), reference, waiting.Token);
        var survivor = service.SubmitAsync(Frame(19), reference);
        Check(writes is [17] && reads == 6 && !survivor.IsCompleted && !withdrawn.IsCompleted,
            "Reads or ordered receivers blocked each other incorrectly.");
        active.Cancel();
        waiting.Cancel();
        var canceled = await Expect<OperationCanceledException>(withdrawn);
        Check(canceled.CancellationToken == waiting.Token && service.Status(18).State == Publication.Absent,
            "Queued withdrawal reached receiver.");
        Check(!first.IsCompleted && !survivor.IsCompleted && writes is [17], "Early queue release.");
        held.SetResult(111);
        var firstError = await Expect<OperationCanceledException>(first);
        Check(firstError.CancellationToken == active.Token && await survivor == 114 && writes is [17, 19],
            "Ordered drain failed.");
        Check(service.Status(17) == new OrderStatus(Publication.Confirmed, new(17, 7, 3, 0), 111) &&
            await service.SubmitAsync(Frame(), reference) == 111 && reads == 6,
            "Cancellation erased a late acknowledgement.");
    }

    private static async Task Validate(EntryPackage app, bool reference)
    {
        int reads = 0, writes = 0, stock = 1;
        var service = new OrderService(app,
            (_, _) => { reads++; return Task.FromResult(stock); },
            (_, _) => { reads++; return Task.FromResult(2); },
            (_, _) => { writes++; return Task.FromResult(0L); },
            (_, _) => throw new InvalidOperationException("Unexpected lookup."), 1);
        foreach (var bad in new[] { Array.Empty<byte>(), Frame(0), Frame(sku: 0), Frame(units: 0) })
            await Expect<ContractException>(service.SubmitAsync(bad, reference));
        await Expect<OperationCanceledException>(service.SubmitAsync(Frame(), reference, new CancellationToken(true)));
        Check(reads == 0 && writes == 0, "Invalid caller reached a provider.");
        Check(await service.SubmitAsync(Frame(), reference) == -1 && service.Status(17).State == Publication.Absent,
            "A shortage used journal capacity.");
        stock = 5;
        await Expect<ContractException>(service.SubmitAsync(Frame(18), reference));
        Check(service.Status(18) == new OrderStatus(Publication.Unknown, new(18, 7, 3, 6)) &&
            await service.ReconcileAsync(17) == new OrderStatus(Publication.Absent) && reads == 4 && writes == 1,
            "Invalid acknowledgement treated as a negative answer.");
    }
}
