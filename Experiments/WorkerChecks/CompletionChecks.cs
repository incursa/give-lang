// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    // The same ready amount and an independently faulting audit cross a
    // library boundary. Only a successful earlier statement permits a save
    // in Split and Guarded. A save in the same statement can already stand.
    private static async Task CheckCompletionBoundaries()
    {
        var prices = new SourceText("""
            namespace Prices;
            public record Ticket { int amount; int audit; }
            public Ticket Quote(int n, int divisor) { return Ticket(n, 12 / divisor); }
            public int Forward(int n) { return n; }
            """, "Prices.gv");
        var till = new SourceText("""
            namespace Till;
            import Prices;
            read int Verify(int n);
            ordered ledger int Save(int amount);

            public int Preview(int n) { return Save(Quote(n, Verify(n)).amount); }
            public serial int Inline(int n) { return Save(Quote(n, Verify(n)).amount); }
            public serial int Split(int n) {
                var ticket = Quote(n, Verify(n));
                return Save(Forward(ticket.amount));
            }
            public serial int Guarded(int n) {
                var audit = 12 / Verify(n);
                var amount = Forward(n);
                return Save(amount) + audit;
            }
            public int Independent(int n) {
                var audit = 12 / Verify(n);
                var amount = Forward(n);
                return Save(amount) + audit;
            }
            """, "Till.gv");
        ImmutableArray<string> exports = ["Till.Preview", "Till.Inline", "Till.Split", "Till.Guarded", "Till.Independent"];
        var wire = GiveModule.Create("Prices", [prices]).Write();
        var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        var source = new GivePackage([till, prices], entries: exports).Model.Write();
        var pinned = new GivePackage([till], modules: [pin], entries: exports).Model.Write();
        Check(source.SequenceEqual(pinned), "Price completion changed across the module boundary");
        var linked = EntryPackage.Read(pinned).Link(exports,
            [new(new("host.Till.Verify", ["int"], "int", Effect.Read)),
             new(new("host.Till.Save", ["int"], "int", Effect.Ordered, "ledger"), "ledger")]);

        foreach (bool reference in new[] { true, false })
        foreach (int workers in new[] { 1, 3 })
        foreach (string name in exports)
        foreach (int divisor in new[] { 0, 3 })
        {
            using var budget = CpuExecution.Limit(workers);
            bool verify = name != "Till.Preview";
            bool early = name is "Till.Preview" or "Till.Inline" or "Till.Independent";
            bool sum = name is "Till.Guarded" or "Till.Independent";
            var reply = Gate();
            int reads = 0, writes = 0;
            var runner = new AsyncEntryRunner(linked[name], (binding, args, _) =>
            {
                Check(args is [42], $"Wrong amount in {name}");
                if (binding.Contract.Effect == Effect.Read)
                {
                    reads++;
                    return reply.Task;
                }
                writes++;
                return Task.FromResult<object>(42);
            }, maxPending: 2);
            var work = runner.RunScheduledAsync([42], new ReadyLoops(workers), reference);
            try
            {
                Check(reads == (verify ? 1 : 0) && writes == (early ? 1 : 0) && (!verify || !work.IsCompleted),
                    $"{name} before reply: {reads} reads, {writes} saves, {work.Status}");
                reply.SetResult(divisor);
                try
                {
                    var result = await work.WaitAsync(Limit);
                    Check((!verify || divisor != 0) && result.Equals(sum ? 46 : 42) && writes == 1,
                        $"{name} lost the audit or repeated the save");
                }
                catch (DivideByZeroException) when (verify && divisor == 0)
                {
                    Check(writes == (early ? 1 : 0), $"{name} wrong visible prefix on failure");
                }
                Check(reads == (verify ? 1 : 0), $"{name} repeated verification");
            }
            finally { reply.TrySetResult(3); await Drain(work); }
        }
        try
        {
            _ = new GivePackage([new("namespace Prices; private const int Tax = 12 / 0; public int Get() { return Tax; }",
                "Invalid.gv")], entries: ["Prices.Get"]);
            throw new InvalidOperationException("Required constant escaped build evaluation");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2015", StringComparison.Ordinal) &&
            e.Message.Contains(nameof(DivideByZeroException), StringComparison.Ordinal)) { }
    }
}
