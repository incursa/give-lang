// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>One item graph applied independently, with one result per input in input order.
/// Workers, cancellation, collection values and providers belong to the invocation.</summary>
public sealed class MapPlan
{
    public Plan Item { get; }
    public string Input => Item.Steps[0].Activity.Type;
    public string Output => Item.Steps[Item.Result - 1].Activity.Type;
    public Activity? Operation { get; }

    private MapPlan(Plan item, Activity? operation) => (Item, Operation) = (item, operation);

    /// <summary>Declare one qualified synchronous capability. Read requires independent, stable reads.</summary>
    public static MapPlan Unary(string name, string input, string output, Effect effect = Effect.Pure)
    {
        if (name == null || !name.Contains('.'))
            throw new InvalidDataException("Expected a qualified map capability name.");
        return Create(Plan.Create([
            new(1, Form.Argument, "Parameter", input, [], [], [], Literal: 0),
            new(2, Form.Apply, name, output, [1], [], [], effect)
        ], 2));
    }

    /// <summary>Accept a single named capability or a closed pure integer graph.
    /// Check even unused activities before a host can admit the first item.</summary>
    public static MapPlan Create(Plan item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var first = item.Steps[0].Activity;
        if (first.Form != Form.Argument || first.Name != "Parameter" || item.Roots is not [_])
            throw new InvalidDataException("A map requires one parameter and one result root.");

        if (item.Steps.Length == 2 && item.Result == 2 &&
            item.Steps[1].Activity is { Form: Form.Apply, Inputs: [1] } op && op.Name.Contains('.'))
        {
            if (op.Effect is not (Effect.Pure or Effect.Read) || !op.Guards.IsEmpty || !op.After.IsEmpty ||
                !Identifier(first.Type) || !Identifier(op.Type) || op.Name.Length > 205 ||
                !op.Name.Split('.').All(Identifier))
                throw new InvalidDataException("Invalid unary map capability.");
            return new(item.AsGeneric(), op);
        }

        foreach (var step in item.Steps)
        {
            var a = step.Activity;
            bool valid = a.Form switch
            {
                Form.Argument => a.Id == 1,
                Form.Constant => a.Name == "Const",
                Form.Select => a.Name == "Select",
                Form.Apply when a.Name == "Copy" => a.Inputs.Length == 1,
                Form.Apply when a.Name is "Add" or "Sub" or "Mul" or "Div" or "Mod" or "Less" or
                    "BitAnd" or "BitOr" or "BitXor" or "Shl" or "Shr" or "Ushr" or
                    "RotateLeft" or "RotateRight" => a.Inputs.Length == 2,
                _ => false
            };
            if (!valid || a.Type != "int" || a.Effect != Effect.Pure)
                throw new InvalidDataException($"Unsupported map item contract at slot {a.Id}.");
        }
        return new(item, null);
    }

    private static bool Identifier(string value) => value.Length is > 0 and <= 200 &&
        (value[0] == '_' || char.IsAsciiLetter(value[0])) &&
        value.All(c => c == '_' || char.IsAsciiLetterOrDigit(c));

    private const string Schema = "monad.map.v1";
    private sealed record Document(string Schema, string Order, string Input, string Output, JsonElement Item);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        using var body = JsonDocument.Parse(PlanDocument.WriteGeneric([new("Item", Item)]));
        return JsonSerializer.Serialize(new Document(Schema, "input", Input, Output, body.RootElement), Json);
    }

    public static MapPlan Read(ReadOnlySpan<byte> json)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Document>(json, Json);
            if (doc is not { Schema: Schema, Order: "input", Item.ValueKind: JsonValueKind.Object })
                throw new InvalidDataException("Expected monad.map.v1 with input order.");
            var exports = PlanDocument.ReadGeneric(Encoding.UTF8.GetBytes(doc.Item.GetRawText()));
            if (exports is not [{ Name: "Item" }])
                throw new InvalidDataException("Expected exactly one Item export.");
            var map = Create(exports[0].Plan);
            if (map.Input != doc.Input || map.Output != doc.Output)
                throw new InvalidDataException("Map type labels disagree with the item plan.");
            // The base reader allows default fields.
            // On this boundary an omitted effect must never become a pure operation.
            using var canonical = JsonDocument.Parse(PlanDocument.WriteGeneric(exports));
            if (!JsonElement.DeepEquals(doc.Item, canonical.RootElement))
                throw new InvalidDataException("Expected explicit, canonical Item fields and effects.");
            return map;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Invalid map JSON.", error);
        }
    }
}
