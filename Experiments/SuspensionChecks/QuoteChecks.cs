// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static class QuoteChecks
{
    private const long Ticket = 9007199254740993;
    private const string Rate = "host.Counter.Rate";
    private static readonly HostBinding Supplier = new(new(Rate, ["int"], "int", Effect.Read));

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    internal static async Task Run(string plans)
    {
        int observations = 0;
        foreach (string revision in new[] { "initial", "edited" })
        {
            var model = EntryPackage.Read(File.ReadAllBytes(Path.Combine(plans, revision, "projections.json")));
            var registrations = model.Link(["Counter.Label", "Counter.Offered"], [Supplier]);
            foreach (string entry in new[] { "Counter.Label", "Counter.Offered" })
            foreach (bool reference in new[] { true, false })
            foreach (var (ticket, zone, grams, rate) in new (long, int, int, int)[] {
                (Ticket, 1, 1, -2), (Ticket, 17, 501, 17), (Ticket, 17, 30000, int.MaxValue),
                (Ticket, 17, 1, -2), (Ticket, 17, 2, -1), (long.MaxValue, 19, 700, 0),
                (0, 17, 1, 17), (Ticket, 0, 1, 17), (Ticket, 17, 0, 17), (Ticket, 17, 30001, 17)
            })
            {
                bool label = entry == "Counter.Label";
                bool valid = ticket > 0 && zone > 0 && grams is >= 1 and <= 30000;
                bool lookup = !label && valid && zone != 1;
                bool contract = !valid || lookup && rate < -1;
                object expected = label ? ticket : !lookup || rate >= 0;
                object[] args = [ticket, zone, grams];
                foreach (string mode in new[] { "sync", "ready", "held" })
                {
                    int count = 0;
                    void Enter(HostBinding binding, object[] values)
                    {
                        Require(lookup && ++count == 1 && binding.Contract.Name == Rate &&
                            values is [int request] && request == zone, $"Unexpected lookup at {entry}");
                    }
                    try
                    {
                        object answer;
                        if (mode == "sync")
                        {
                            var runner = new EntryRunner(registrations[entry], (b, a) => { Enter(b, a); return rate; });
                            answer = reference ? runner.RunChecked(args) : runner.Run(args);
                        }
                        else
                        {
                            var reply = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                            if (mode == "ready") reply.SetResult(rate);
                            var runner = new AsyncEntryRunner(registrations[entry], (b, a, _) => { Enter(b, a); return reply.Task; });
                            var run = reference ? runner.RunCheckedAsync(args) : runner.RunAsync(args);
                            if (mode == "held" && lookup)
                            {
                                Require(count == 1 && !run.IsCompleted, "Expected a suspended carrier");
                                reply.SetResult(rate);
                            }
                            answer = await run.WaitAsync(TimeSpan.FromSeconds(5));
                        }
                        Require(!contract && answer.Equals(expected), $"Unexpected {entry} result {answer}");
                    }
                    catch (ContractException) when (contract) { }
                    Require(count == (lookup ? 1 : 0), $"Missing or extra call at {entry}");
                    observations++;
                }
            }
        }
        Console.WriteLine($"PASS {observations} quote projections with both tariff pins, contracts and exact calls");
    }
}
