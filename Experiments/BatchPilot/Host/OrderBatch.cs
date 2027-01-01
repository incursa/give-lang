// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Acme;
using Monad.Runtime;
using System.Text.Json.Serialization;

namespace BatchPilot;

public sealed record OrderResult(int Line, string? OrderId, int? TotalCents, string? Error)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallbackEvent[]? Trace { get; init; }
}

/// <summary>Prices independent orders against thread-safe, cancellation-aware read providers.</summary>
public sealed class OrderBatch
{
    private readonly Func<string, int, CancellationToken, Task<string[]>> quote;
    private readonly Func<string, int, CancellationToken, Task<int>> delivery;

    public OrderBatch(Func<string, int, CancellationToken, Task<string[]>> quote,
        Func<string, int, CancellationToken, Task<int>> delivery)
    {
        this.quote = quote ?? throw new ArgumentNullException(nameof(quote));
        this.delivery = delivery ?? throw new ArgumentNullException(nameof(delivery));
    }

    /// <summary>Leave the source stream open. Return rows in file order after all admitted work settles.</summary>
    public async Task<OrderResult[]> RunAsync(Stream csv, int jobs = 4, CancellationToken cancellationToken = default,
        bool trace = false)
    {
        ArgumentNullException.ThrowIfNull(csv);
        if (jobs is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(jobs));
        cancellationToken.ThrowIfCancellationRequested();
        var rows = await Intake.ReadAsync(csv, cancellationToken);
        var results = new OrderResult[rows.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, rows.Count), options, async (index, token) =>
        {
            var row = rows[index];
            int? total = null;
            string? error = row.Error;
            // Scope one trace per row so overlapping orders cannot share events.
            using var recording = trace ? CallbackTrace.Begin() : null;
            if (error == null)
            {
                try
                {
                    total = await Grocery.TotalCents(row.Sku, row.Quantity, row.Zone,
                        FetchQuote, UnitCents, DeliveryCents, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (OrderRejected ex) { error = ex.Code; }
                catch (InvalidDataException) { error = "invalid_quote"; }
            }
            results[index] = new(row.Line, row.Id, total, error) { Trace = recording?.Snapshot() };
        });
        return results;
    }

    // Only provider faults are recoverable as provider_error. Compiler or host bugs surface.
    private static async Task<T> Invoke<T>(Func<string, int, CancellationToken, Task<T>> provider,
        string key, int amount, CancellationToken token)
    {
        try { return await provider(key, amount, token); }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested && ex.CancellationToken == token)
        {
            throw;
        }
        catch (OrderRejected) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new OrderRejected("provider_error", ex);
        }
    }

    private Task<string[]> FetchQuote(string sku, int quantity, CancellationToken token) =>
        Invoke(quote, sku, quantity, token);

    // Even at 999 units, these caps keep all intermediate cents within Int32.
    private static int UnitCents(string[] offer, string sku)
    {
        if (offer is not [var quotedSku, var price] || quotedSku != sku ||
            !int.TryParse(price, NumberStyles.None, CultureInfo.InvariantCulture, out int cents) ||
            cents is < 1 or > 100_000 || price != cents.ToString(CultureInfo.InvariantCulture))
            throw new OrderRejected("invalid_quote");
        return cents;
    }

    private async Task<int> DeliveryCents(string zone, int subtotal, CancellationToken token)
    {
        int fee = await Invoke(delivery, zone, subtotal, token);
        return fee is >= 0 and <= 100_000 ? fee : throw new OrderRejected("invalid_delivery");
    }
}

internal sealed class OrderRejected(string code, Exception? cause = null) : Exception(code, cause)
{
    internal string Code { get; } = code;
}

// A stock snapshot per order. No reservations, shared counters or network calls.
internal static class Market
{
    internal static readonly OrderBatch Batch = new(Quote, Delivery);

    internal static async Task<string[]> Quote(string sku, int quantity, CancellationToken token)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        var (cents, stock) = sku switch
        {
            "APPLES" => (225, 60),
            "OATS" => (450, 48),
            "RICE" => (1299, 40),
            "MILK" => (375, 16),
            _ => throw new OrderRejected("unknown_sku")
        };
        if (quantity > stock) throw new OrderRejected("insufficient_stock");
        return [sku, cents.ToString(CultureInfo.InvariantCulture)];
    }

    internal static Task<int> Delivery(string zone, int subtotal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(zone switch
        {
            "pickup" => 0,
            "local" => subtotal < 2500 ? 499 : 299,
            "rural" => 899,
            _ => throw new OrderRejected("invalid_zone")
        });
    }
}
