// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Two pure byte-prefix operations on stable bytes. Reset returns the length
/// of the next independent region. Cut returns the first record length in a region.
/// Both return a positive length, consuming the remaining suffix at EOF. Only the
/// last record of a region can be shorter than Minimum. Output order is input order.</summary>
public sealed class RangePlan
{
    public string Reset { get; }
    public string Cut { get; }
    public int Minimum { get; }

    internal static bool Qualified(string? s) => s is { Length: > 0 and <= 200 } && s.Contains('.') &&
            s.Split('.').All(part => part.Length > 0 && (part[0] == '_' || char.IsAsciiLetter(part[0])) &&
                part.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)));

    public RangePlan(string reset, string cut, int minimum)
    {
        if (!Qualified(reset) || !Qualified(cut) || minimum < 1)
            throw new InvalidDataException("Expected qualified reset and cut names and a positive minimum.");
        (Reset, Cut, Minimum) = (reset, cut, minimum);
    }

    private const string Schema = "monad.ranges.v1";
    private sealed record Wire(string Schema, string Order, string Reset, string Cut, int Minimum);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write() => JsonSerializer.Serialize(new Wire(Schema, "input", Reset, Cut, Minimum), Json);

    public static RangePlan Read(ReadOnlySpan<byte> input)
    {
        if (input.Length > 8192) throw new InvalidDataException("Range document exceeds 8 KiB.");
        try
        {
            var doc = JsonSerializer.Deserialize<Wire>(input, Json);
            if (doc is not { Schema: Schema, Order: "input" })
                throw new InvalidDataException("Expected ordered monad.ranges.v1.");
            return new(doc.Reset, doc.Cut, doc.Minimum);
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid range document.", error); }
    }
}
