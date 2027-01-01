// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

internal static class Providers
{
    // Replace the function in the test harness before the module is checked
    // and pinned. Each build picks exactly one provider.
    public static GiveModule Alternate(string path, byte[] original, bool incorrectTie = false)
    {
        var source = File.ReadAllText(path);
        var main = SyntaxTree.ParseText(source).Root.Functions.Single(f => f.Name.Text == "RoundEven");
        var replacement = File.ReadAllText("Experiments/DecimalChecks/Halves.gv");
        // Negative control. Round every midpoint away from zero while
        // retaining the same signature, result scale and contract metadata.
        if (incorrectTie) replacement = replacement.Replace("Narrow(quotient & 1)", "1");
        var alternate = source[..main.Span.Start] + replacement + source[main.Span.End..];
        var wire = GiveModule.Create("Decimal", SyntaxTree.ParseText(alternate)).Write();
        var before = JsonElement.Parse(original);
        var after = JsonElement.Parse(wire);
        foreach (var section in new[] {"schema", "name", "types", "exports", "contracts"})
            if (!JsonElement.DeepEquals(before.GetProperty(section), after.GetProperty(section)))
                throw new Exception("Changed API section " + section);
        if (original.SequenceEqual(wire)) throw new Exception("Expected distinct pin inputs");
        return GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    }

    public static void ComparePlans(ScalarPlan member, ScalarPlan direct, string label)
    {
        if (member.Write() != direct.Write())
            throw new Exception("Receiver and free call differ for " + label);
        Console.WriteLine($"{label}: identical member and direct plans, {member.Body.Steps.Length} main slots");
    }
}
