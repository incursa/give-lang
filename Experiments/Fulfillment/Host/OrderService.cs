// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace Fulfillment;

public readonly record struct Receipt(Order Order, long Number);
public enum Publication { Absent, Checking, Publishing, Unknown, Confirmed }
public readonly record struct OrderStatus(Publication State, Order? Attempt = null, long? Receipt = null);

public enum BlockReason { InProgress, DifferentOrder, MissingReceipt, JournalFull }
public sealed class OrderBlockedException(BlockReason reason) : InvalidOperationException(reason.ToString())
{
    public BlockReason Reason { get; } = reason;
}

/// <summary>One bounded, process-local journal for one supplier. A positive
/// receipt is evidence even when the caller canceled before observing it.</summary>
public sealed class OrderService
{
    private const string Inspection = "Fulfillment.Gateway.InspectOrder";
    private readonly record struct Key(long Id, int Sku, int Units);
    private sealed class Reservation(Key key)
    {
        internal readonly Key Key = key;
        internal OrderStatus Status = new(Publication.Checking);
        internal bool Active = true;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<long, Reservation> journal = [];
    private readonly int capacity;
    private readonly EntryRunner inspect;
    private readonly LinkedEntry entry;
    private readonly Func<int, CancellationToken, Task<int>> stock, price;
    private readonly Func<Order, CancellationToken, Task<long>> publish;
    private readonly Func<long, CancellationToken, Task<Receipt?>> lookup;
    private readonly EffectDomain domain;

    public OrderService(EntryPackage package, Func<int, CancellationToken, Task<int>> stock,
        Func<int, CancellationToken, Task<int>> price, Func<Order, CancellationToken, Task<long>> publish,
        Func<long, CancellationToken, Task<Receipt?>> lookup, int capacity = 4096, EffectDomain? effects = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity = capacity;
        this.stock = stock ?? throw new ArgumentNullException(nameof(stock));
        this.price = price ?? throw new ArgumentNullException(nameof(price));
        this.publish = publish ?? throw new ArgumentNullException(nameof(publish));
        this.lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        inspect = new(package.Link([Inspection], [])[Inspection],
            static (_, _) => throw new InvalidDataException("Inspection must be pure."));
        entry = Submission.Link(package);
        domain = effects ?? new();
    }

    public OrderStatus Status(long id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        lock (gate) return journal.TryGetValue(id, out var found) ? found.Status : new(Publication.Absent);
    }

    public async Task<long> SubmitAsync(byte[] frame, bool reference = false,
        CancellationToken token = default, AsyncEntryLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        token.ThrowIfCancellationRequested();
        // One snapshot for both entries, even when a provider mutates the original.
        var bytes = (byte[])frame.Clone();
        var result = (PublishedRecord)(reference ? inspect.RunChecked([bytes], token) : inspect.Run([bytes], token));
        var fields = result.Fields;
        var key = new Key((long)fields["id"], (int)fields["sku"], (int)fields["units"]);
        Reservation current;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (journal.TryGetValue(key.Id, out var prior))
            {
                if (prior.Key != key) throw new OrderBlockedException(BlockReason.DifferentOrder);
                if (prior.Active) throw new OrderBlockedException(BlockReason.InProgress);
                return prior.Status.Receipt ?? throw new OrderBlockedException(BlockReason.MissingReceipt);
            }
            if (journal.Count >= capacity) throw new OrderBlockedException(BlockReason.JournalFull);
            journal.Add(key.Id, current = new(key));
        }

        try
        {
            // Bind this request's reservation by identity. A callback supplying a
            // different order cannot use another invocation's reservation.
            var call = new Submission(entry, stock, price, (order, ct) => Dispatch(current, order, ct), domain);
            var answer = await call.SubmitAsync(bytes, reference, token, log).ConfigureAwait(false);
            lock (gate)
            {
                if (answer == -1 ? current.Status.State != Publication.Checking : current.Status.Receipt != answer)
                    throw new InvalidDataException("Result does not match the receiver's acknowledgement.");
            }
            return answer;
        }
        finally
        {
            lock (gate)
            {
                current.Active = false;
                if (current.Status.State == Publication.Checking) journal.Remove(key.Id);
            }
        }
    }

    private async Task<long> Dispatch(Reservation current, Order order, CancellationToken token)
    {
        lock (gate)
        {
            if (!current.Active || current.Key != new Key(order.Id, order.Sku, order.Units) ||
                order.Charge < 0 || current.Status.State != Publication.Checking)
                throw new InvalidDataException("Unexpected publication.");
            token.ThrowIfCancellationRequested();
            current.Status = new(Publication.Publishing, order);
        }
        long number = 0;
        try
        {
            number = await publish(order, token).ConfigureAwait(false);
            return number; // The Give contract rejects nonpositive acknowledgements.
        }
        finally
        {
            lock (gate) current.Status = number > 0
                ? new(Publication.Confirmed, order, number) : new(Publication.Unknown, order);
        }
    }

    public async Task<OrderStatus> ReconcileAsync(long id, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        token.ThrowIfCancellationRequested();
        Reservation current;
        lock (gate)
        {
            if (!journal.TryGetValue(id, out current!)) return new(Publication.Absent);
            if (current.Active) throw new OrderBlockedException(BlockReason.InProgress);
            if (current.Status.State != Publication.Unknown) return current.Status;
            current.Active = true;
        }
        try
        {
            var found = await lookup(id, token).ConfigureAwait(false);
            lock (gate)
            {
                if (found is { } receipt)
                {
                    if (receipt.Number <= 0 || current.Status.Attempt != receipt.Order)
                        throw new InvalidDataException("Receipt does not match the original publication.");
                    current.Status = new(Publication.Confirmed, receipt.Order, receipt.Number);
                }
                return current.Status;
            }
        }
        finally { lock (gate) current.Active = false; }
    }
}
