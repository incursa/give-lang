// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

// Test fixture for typed calls with an application-scoped publication. The
// host never implements Decimal arithmetic or accesses its representation.
internal static class Billing
{
    internal static int Run(EntryPackage package, bool strict)
    {
        const string entry = "Store.Billing.Charge";
        const string prefix = "host.Store.Billing.";
        var linked = package.Link([entry], [
            new(new(prefix + "Admit", ["int"], "int", Effect.Ordered, "policy"), "policy"),
            new(new(prefix + "Amount", ["int"], "text", Effect.Read)),
            new(new(prefix + "Post", ["text"], "text", Effect.Ordered, "ledger", ["totals", "charges"]), "ledger")
        ])[entry];
        string input = "";
        int sequence = 0, posted = 0;
        List<string> calls = [];
        var runner = new EntryRunner(linked, (binding, values) =>
        {
            var op = binding.Contract.Name[prefix.Length..];
            calls.Add(op);
            return op switch
            {
                "Admit" when (int)values[0] == sequence => input == "deny" ? 0 : 1,
                "Amount" when (int)values[0] == sequence => input,
                "Post" => Publish((string)values[0]),
                _ => throw new InvalidDataException("Invalid billing request.")
            };
        });
        string Publish(string text) { posted++; return text; }

        while (Console.ReadLine() is { } line)
        {
            input = line;
            sequence++;
            calls.Clear();
            string? result = null, failed = null, error = null;
            try
            {
                result = (string)(strict ? runner.RunChecked([sequence]) : runner.Run([sequence]));
            }
            catch (CompositionException e)
            {
                failed = e.Part;
                error = e.GetBaseException().GetType().Name;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { sequence, result, calls, posted, failed, error }));
        }
        return 0;
    }
}
