// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;

namespace Monad.Compiler;

public sealed partial class GiveModule
{
    private const string TheoremSchema = "give.module.v18";
    private const string TheoremPackage = "GV2114: Theorems require a scoped package with current Give.";

    /// <summary>The original scoped sources include checked theorem declarations.</summary>
    public bool UsesTheorems => scoped?.Proofs != null;

    // A seal covers every declaration, including private lemmas. Do not
    // replay an initializer under a relabeled document or unchecked proof.
    private static bool CheckProofSchema(ImmutableArray<GiveUnit> units, string? expectedSchema, bool predicates)
    {
        bool present = units.Any(u => !u.Root.Theorems.IsEmpty);
        if (expectedSchema != null && predicates != (expectedSchema == PredicateSchema))
            throw new InvalidDataException("GV2114: Predicate module schema does not match its source.");
        if (!predicates && expectedSchema != null && present != (expectedSchema == TheoremSchema))
            throw new InvalidDataException("GV2114: Theorem module schema does not match its source.");
        if (!present) return false;
        if (units.Any(u => u.Root.UsesClosedGenerics) &&
            !(predicates && units is [{ TemplateLibrary: true, Root.UsesGenericPairs: false }]))
            throw new InvalidDataException("GV2114: Only a single unary predicate template library can include theorems with open generic declarations.");
        return true;
    }

    private static byte[] WriteTheorems(Scope scope, object surface, byte[] proofs)
    {
        // The ordinary ABI and public theorem signatures are separate. A
        // theorem never enters the list of callable exports.
        var signatures = scope.Units.SelectMany(u => u.Root.Theorems
            .Where(t => u.PublicTheorems.Contains(t.Name.Text))
            .Select(t => new
            {
                name = t.Name.Text,
                parameters = t.Parameters.Select((p, i) => new { name = p.Text, type = t.ParameterTypes[i].Text }),
                rewrite = t.Rewrite?.Text ?? "none"
            }));
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            foreach (var property in JsonSerializer.SerializeToElement(surface).EnumerateObject())
                property.WriteTo(writer);
            writer.WritePropertyName("theorems");
            JsonSerializer.Serialize(writer, signatures);
            writer.WritePropertyName("proofs");
            writer.WriteRawValue(proofs);
            writer.WriteEndObject();
        }
        return output.ToArray();
    }
}
