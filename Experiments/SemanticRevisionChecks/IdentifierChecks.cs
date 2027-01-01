// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;

internal static class IdentifierChecks
{
    public static int Run()
    {
        const string symbol = "\U0001F30D";
        const string replacement = "\uFFFD";
        const string export = "Ship" + symbol;
        var step = new Activity(1, Form.Apply, "Load" + symbol, "Item" + symbol, [], [], []);
        Activity Claim(int id, string resource) => step with { Id = id, Effect = Effect.Ordered, Resource = resource };
        // A replacement character is a valid key. It must only order subsequent claims of that key.
        string[] keys = [replacement, symbol, replacement, "?", symbol];
        int?[] expected = [null, null, 1, null, 2];
        var plan = Plan.Create([.. keys.Select((key, i) => Claim(i + 1, key))], keys.Length);
        int verified = 0;

        void CheckOrder(Plan candidate)
        {
            if (candidate.Steps.Length != keys.Length ||
                !candidate.Steps.Select(s => s.Previous).SequenceEqual(expected) ||
                !candidate.Steps.Select(s => s.Activity.Resource).SequenceEqual(keys) ||
                candidate.Steps.Any(s => s.Activity.Name != step.Name || s.Activity.Type != step.Type))
                throw new InvalidDataException("Ordered claims or identifiers changed.");
            verified++;
        }

        CheckOrder(plan);
        var text = PlanDocument.Write([new(export, plan)]);
        var reopened = PlanDocument.Read(Encoding.UTF8.GetBytes(text));
        if (reopened is not [{ Name: export }] || PlanDocument.Write(reopened) != text)
            throw new InvalidDataException("The exported name or wire representation changed.");
        CheckOrder(reopened[0].Plan);

        void Reject(string field, int position, Action action)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.InnerException is EncoderFallbackException bad &&
                bad.Index == position)
            {
                verified++;
                return;
            }
            throw new InvalidDataException($"Expected refusal of {field} at UTF-16 offset {position}.");
        }

        foreach (var (invalid, offset) in new[]
        {
            ("\uD800", 0), ("\uDC00", 0), ("a\uD800b", 1),
            (symbol + "\uDC00", 2), ("a" + symbol + "\uD800", 3)
        })
        {
            // No document writer runs on the first three paths.
            Reject("name", offset, () => Plan.Create([step with { Name = invalid }], 1));
            Reject("type", offset, () => Plan.Create([step with { Type = invalid }], 1));
            Reject("resource", offset, () => Plan.Create([Claim(1, replacement), Claim(2, invalid)], 2));
            Reject("export", offset, () => PlanDocument.Write([new(invalid, plan)]));
        }
        if (PlanDocument.Write([new(export, plan)]) != text)
            throw new InvalidDataException("A rejected export changed an existing plan.");
        return verified + 1;
    }
}
