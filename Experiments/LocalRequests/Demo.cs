// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using Monad.MapExecution;

namespace LocalRequests;

// One process owns one authorized request. The debugger observes the same
// AsyncEntryLog through completion. Replaying it never touches this channel.
internal abstract class Demo
{
    // The terminal result belongs to the request. An event cap can
    // truncate history without erasing a known result or host error.
    private sealed record View(string Run, string Entry, string RequestId, string Scenario, string Stage,
        IReadOnlyList<AsyncEntryLog.Event> Events, bool Finished, bool Truncated,
        string? Publication, int Calls, int Writes, string? Result,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProviderError,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HostLimit,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GiveFailure,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TableProject.PendingSite[]? PendingSites);
    protected int Calls, Writes;
    protected virtual string? Publication => null;
    protected abstract Task<string?> Start(AsyncEntryLog log, CancellationToken token);
    protected abstract void Release(bool approved);
    protected virtual Task ObserveCancellation(AsyncEntryLog log) => Task.CompletedTask;

    internal static async Task Run(Commands input)
    {
        var fixture = new Fixture(await input.Read(24 << 20) ?? throw new InvalidDataException("Missing project."));
        Demo request = fixture.Table != null ? new TableRequest(fixture.Table) : (fixture.Entry, fixture.CanPublish) switch
        {
            (Fulfillment.Submission.Entry, true) => new OrderRequest(fixture),
            (QuoteRequest.Entry, false) => new QuoteRequest(fixture),
            _ => throw new InvalidDataException("No local provider for this application.")
        };
        await request.Serve(input, fixture);
    }

    private async Task Serve(Commands input, Fixture fixture)
    {
        using var cancel = new CancellationTokenSource();
        var log = new AsyncEntryLog();
        string stage = "ready";
        Task<string?>? work = null;
        void Show(string next, string? result = null, string? providerError = null, string? hostLimit = null,
            string? giveFailure = null)
        {
            var snapshot = log.Read();
            stage = next;
            Commands.Reply(new View(fixture.Run, fixture.Entry, fixture.RequestId, fixture.Scenario, stage,
                snapshot.Events, snapshot.Finished, snapshot.Truncated, Publication, Calls, Writes,
                result, providerError, hostLimit, giveFailure,
                next == "held" ? fixture.Table?.Locate(snapshot, Calls) : null));
        }
        async Task Finish()
        {
            try { Show("completed", await work!); }
            catch (MissingRowException) when (fixture.Table != null && work!.IsFaulted)
            {
                Show("failed", providerError: "MissingRow");
            }
            catch (EntryCallLimitException) when (fixture.Table != null && work!.IsFaulted)
            {
                Show("failed", hostLimit: "Calls");
            }
            catch (IterationLimitException) when (fixture.Table != null && work!.IsFaulted)
            {
                Show("failed", hostLimit: "Visits");
            }
            catch (Exception error) when (!fixture.CanPublish && work!.IsFaulted &&
                ScalarRunner.Classify(error) is { } failure)
            {
                Show("failed", giveFailure: fixture.Table == null ? null : failure.ToString());
            }
        }
        async Task Drain()
        {
            Release(approved: false);
            try { await work!; }
            catch (OperationCanceledException error) when (error.CancellationToken == cancel.Token)
            {
                if (Writes != 0) throw new InvalidDataException("Cancellation branch published.");
                return;
            }
            throw new InvalidDataException("Request did not observe cancellation.");
        }

        Commands.Reply(fixture.Ready);
        try
        {
            while (await input.Read(16) is { } command)
            {
                switch (command, stage)
                {
                    case ("start", "ready"):
                        work = Start(log, cancel.Token);
                        if (work.IsCompleted) await Finish();
                        else
                        {
                            if (Calls < 1 || log.Read().Events.Count(e => e.Phase == "pending") != Calls)
                                throw new InvalidDataException("Missing held lookup.");
                            Show("held");
                        }
                        break;
                    case ("cancel", "held"):
                        cancel.Cancel();
                        await ObserveCancellation(log);
                        Show("draining");
                        break;
                    case ("drain", "draining"):
                        await Drain();
                        Show("canceled");
                        break;
                    case ("release", "held"):
                        Release(approved: true);
                        await Finish();
                        break;
                    case ("close", _): return;
                    default: throw new InvalidDataException("Unexpected editor command.");
                }
            }
        }
        finally
        {
            if (work is { IsCompleted: false })
            {
                cancel.Cancel();
                await Drain();
            }
        }
    }
}
