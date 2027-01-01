// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Bounded byte-string search. For each extension test i &lt; j in
/// lexicographic order, stopping at the first nonzero pair result. The next
/// action depends on this flag, prefix length, depth limit and split depth.</summary>
public sealed class PrefixSearchPlan
{
    public Plan Pair { get; }
    public Plan Decide { get; }
    private const string Schema = "monad.prefix-search.v1";

    public PrefixSearchPlan(Plan pair, Plan decide)
    {
        Pair = Validate(pair, 3);
        Decide = Validate(decide, 4);
    }

    // The closed subset admits total, side-effect-free integer functions.
    // Validate dormant branches as well as the demanded result.
    private static Plan Validate(Plan plan, int parameters)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Steps.Count(s => s.Activity.Form == Form.Argument) != parameters ||
            plan.Roots.Length != 1)
            throw new InvalidDataException($"Expected {parameters} inputs and one result.");
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            bool supported = a.Form switch
            {
                Form.Argument => a.Name == "Parameter",
                Form.Constant => a.Name == "Const",
                Form.Select => a.Name == "Select",
                Form.Apply when a.Name == "Copy" => a.Inputs.Length == 1,
                Form.Apply when a.Name is "Add" or "Sub" or "Mul" or "Less" => a.Inputs.Length == 2,
                _ => false
            };
            if (!supported || a.Type != "int" || a.Effect != Effect.Pure || !a.After.IsEmpty)
                throw new InvalidDataException($"Expected total integer computation at slot {a.Id}.");
        }
        return plan;
    }

    private sealed record Document(string Schema, JsonElement Rules);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        using var body = JsonDocument.Parse(PlanDocument.Write([new("Pair", Pair), new("Decide", Decide)]));
        return JsonSerializer.Serialize(new Document(Schema, body.RootElement), Json);
    }

    public static PrefixSearchPlan Read(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Document>(bytes, Json);
            if (doc is not { Schema: Schema, Rules.ValueKind: JsonValueKind.Object })
                throw new InvalidDataException($"Expected {Schema}.");
            var exports = PlanDocument.Read(Encoding.UTF8.GetBytes(doc.Rules.GetRawText()));
            using var canonical = JsonDocument.Parse(PlanDocument.Write(exports));
            if (exports is not [{ Name: "Pair" }, { Name: "Decide" }] ||
                !JsonElement.DeepEquals(doc.Rules, canonical.RootElement))
                throw new InvalidDataException("Expected explicit Pair and Decide plans in that order.");
            return new(exports[0].Plan, exports[1].Plan);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid prefix search JSON.", e);
        }
    }
}
