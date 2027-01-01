// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace LocalRequests;

// The ticket is an ordinary Give long. Only the transport uses decimal text.
// A carrier that settles late stays held until release or cancellation drain.
internal sealed class QuoteRequest : Demo
{
    internal const string Entry = "Counter.Quote";
    private const string Provider = "host.Counter.Rate";
    private readonly TaskCompletionSource<object> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AsyncEntryRunner runner;
    private readonly long ticket;
    private readonly int zone, grams, rate;
    private readonly bool include;

    internal QuoteRequest(Fixture fixture)
    {
        ticket = fixture.Id;
        (zone, grams, include, rate) = fixture.Scenario switch
        {
            "standard" => (17, 501, true, 17),
            "available" => (18, 30000, false, int.MaxValue),
            "overflow" => (18, 30000, true, int.MaxValue),
            "local" => (1, 501, true, 0),
            "missing" => (19, 501, true, -1),
            "free" => (20, 501, true, 0),
            _ => throw new InvalidDataException("Unknown quote.")
        };
        var grant = new HostBinding(new(Provider, ["int"], "int", Effect.Read));
        var link = fixture.Package.Link([Entry], [grant])[Entry];
        runner = new AsyncEntryRunner(link, (binding, args, _) =>
        {
            if (binding.Contract.Name != Provider || ++Calls != 1 || zone == 1 ||
                args is not [int requested] || requested != zone)
                throw new InvalidDataException("Unexpected carrier lookup.");
            return response.Task;
        }, maxPending: 1);
    }

    protected override async Task<string?> Start(AsyncEntryLog log, CancellationToken token)
    {
        var record = (PublishedRecord)await runner.RunAsync([ticket, zone, grams, include], token, log: log);
        if (record.Type != "Estimate" || record.Fields.Count != 3 || (long)record.Fields["ticket"] != ticket ||
            Calls != (zone == 1 ? 0 : 1)) throw new InvalidDataException("Mismatched estimate.");
        if (!(bool)record.Fields["available"]) return "Unavailable";
        if (!include) return "Available, price skipped";
        return FormattableString.Invariant($"Available, {record.Fields["cents"]} cents");
    }

    protected override void Release(bool approved) => response.TrySetResult(rate);
}
