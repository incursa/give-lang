// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Fulfillment;
using Monad.MapExecution;

namespace LocalRequests;

internal sealed class OrderRequest : Demo
{
    private readonly TaskCompletionSource<int> stock = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> price = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly OrderService service;
    private CancellationToken stockToken;
    private bool authorized;

    internal OrderRequest(Fixture fixture)
    {
        if (fixture.Id != 17 || fixture.Scenario != "submit") throw new InvalidDataException("Unexpected order.");
        service = new OrderService(fixture.Package,
            (_, token) => { Calls++; stockToken = token; return stock.Task; },
            (_, _) => { Calls++; return price.Task; },
            (order, token) =>
            {
                Calls++;
                token.ThrowIfCancellationRequested();
                if (!authorized || order != new Order(17, 7, 3, 27) || Writes != 0)
                    throw new InvalidDataException("Unexpected local publication.");
                Writes++;
                return Task.FromResult(101L);
            }, (_, _) => throw new InvalidOperationException("The demo never retries."));
    }

    protected override string Publication => service.Status(17).State.ToString();

    protected override async Task<string?> Start(AsyncEntryLog log, CancellationToken token)
    {
        var receipt = await service.SubmitAsync(Convert.FromHexString("000000000000001100070003"),
            token: token, log: log);
        if (receipt != 101 || Writes != 1) throw new InvalidDataException("Missing receipt.");
        return null;
    }

    protected override void Release(bool approved)
    {
        authorized = approved;
        if (!approved) stock.TrySetCanceled(stockToken);
        price.TrySetResult(9);
        if (approved) stock.TrySetResult(5);
    }

    protected override async Task ObserveCancellation(AsyncEntryLog log)
    {
        stock.TrySetCanceled(stockToken);
        while (true)
        {
            var view = log.Read();
            if (view.Finished || view.Truncated) throw new InvalidDataException("Lost held snapshot.");
            if (view.Events.Any(e => e.Provider == "host.Fulfillment.Api.Available" && e.Phase == "canceled")) return;
            await log.WaitForChangeAsync(view.Events.Count);
        }
    }
}
