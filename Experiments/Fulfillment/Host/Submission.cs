// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace Fulfillment;

public readonly record struct Order(long Id, int Sku, int Units, int Charge);

/// <summary>Bindings for the three capabilities declared in Api.gv.</summary>
public sealed class Submission
{
    public const string Entry = "Fulfillment.Api.Submit";
    private const string Prefix = "host.Fulfillment.Api.";
    private readonly AsyncEntryRunner runner;

    public static LinkedEntry Link(EntryPackage package) => package.Link([Entry], [
        new(new(Prefix + "Available", ["int"], "int", Effect.Read)),
        new(new(Prefix + "UnitPrice", ["int"], "int", Effect.Read)),
        new(new(Prefix + "Publish", ["long", "int", "int", "int"], "long",
            Effect.Ordered, "fulfillment"), "fulfillment")
    ])[Entry];

    public Submission(LinkedEntry entry,
        Func<int, CancellationToken, Task<int>> stock,
        Func<int, CancellationToken, Task<int>> price,
        Func<Order, CancellationToken, Task<long>> publish,
        EffectDomain? effects = null, int maxPending = 32)
    {
        ArgumentNullException.ThrowIfNull(stock);
        ArgumentNullException.ThrowIfNull(price);
        ArgumentNullException.ThrowIfNull(publish);
        runner = new(entry, Dispatch, effects, maxPending: maxPending);

        async Task<object> Dispatch(HostBinding binding, object[] args, CancellationToken token)
        {
            switch (binding.Contract.Name)
            {
                case Prefix + "Available": return await stock((int)args[0], token).ConfigureAwait(false);
                case Prefix + "UnitPrice": return await price((int)args[0], token).ConfigureAwait(false);
                case Prefix + "Publish":
                    var order = new Order((long)args[0], (int)args[1], (int)args[2], (int)args[3]);
                    return await publish(order, token).ConfigureAwait(false);
                default: throw new InvalidDataException("Unknown fulfillment operation.");
            }
        }
    }

    public async Task<long> SubmitAsync(byte[] frame, bool reference = false, CancellationToken token = default,
        AsyncEntryLog? log = null) => (long)await (reference
            ? runner.RunCheckedAsync([frame], token, log: log)
            : runner.RunAsync([frame], token, log: log)).ConfigureAwait(false);
}
