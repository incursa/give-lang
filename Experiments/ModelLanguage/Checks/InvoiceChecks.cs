// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    // The first codec profile carries the price rules. The compiled console
    // application additionally needs a record, Unicode and an ordered callback.
    // Keep these distinct instead of erasing those parts during conversion.
    private static void Invoice(CheckedModel rules, EntryPackage program)
    {
        var total = Pure(rules, "Store.Total");
        var free = Pure(rules, "Store.IsFree");
        var messages = new List<string>();
        var stdout = new HostBinding(new("host.Store.Console.WriteLine", ["text"], "int", Effect.Ordered, "stdout"), "console");
        var linked = program.Link(["Store.main"], [stdout])["Store.main"];
        var console = new EntryRunner(linked, (_, args) => { messages.Add((string)args[0]); return 0; });
        Require(linked.Entry.Inputs is ["int"] && linked.Entry.Output == "int", "Unexpected invoice signature.");
        Require(linked.Entry.Plan.Roots.Length == 2, "Lost the separate write obligation.");
        try
        {
            _ = new CheckedModel(program);
            throw new InvalidOperationException("The original profile silently erased records or text.");
        }
        catch (InvalidDataException) { }

        int pairs = 0, apps = 0;
        foreach (int units in new[] { int.MinValue, -1, 0, 1, 2, 3, 46340, 46341, 17179869, 17179870, int.MaxValue })
        foreach (int rate in new[] { int.MinValue, -1, 0, 1, 2, 125, 46340, 46341, int.MaxValue })
        {
            long amount = (long)units * rate;
            Type? fault = units < 0 || rate < 0 ? typeof(ContractException) :
                amount > int.MaxValue ? typeof(OverflowException) : null;
            string context = $"Line({units}, {rate})";
            foreach (bool guided in new[] { false, true })
            {
                object Run(EntryRunner runner, params object[] input)
                {
                    try { return guided ? runner.Run(input) : runner.RunChecked(input); }
                    catch (Exception error) when (error is ContractException or OverflowException)
                    {
                        return error.GetType();
                    }
                }
                Require(Run(total, units, rate).Equals(fault == null ? (object)(int)amount : fault),
                    $"Incorrect total for {context}.");
                Require(Run(free, units, rate).Equals(fault == null ? (object)(amount == 0) : fault),
                    $"Incorrect zero test for {context}.");
                if (rate != 125) continue;
                messages.Clear();
                object status = Run(console, units);
                string line = amount == 0 ? "Invoice 0 cents (free)" : FormattableString.Invariant($"Invoice {amount} cents");
                Require(fault == null ? status is 0 && messages.SequenceEqual([line]) :
                    status.Equals(fault) && messages.Count == 0, $"Incorrect exit, failure or write for {context}.");
            }
            pairs++;
            if (rate == 125) apps++;
        }
        Console.WriteLine($"PASS {pairs} checked/guided invoice prices and zero tests, {apps} console cases including fault before write");
    }
}
