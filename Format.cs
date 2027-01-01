// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad;

public static class Format
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 96
    };

    // A witness embeds source under an extra object and may originate from the
    // text frontend (128 nested blocks). Keep the standalone JSON input limit.
    private static readonly JsonSerializerOptions WitnessOptions = new(Options) { MaxDepth = 320 };
    private static JsonSerializerOptions Settings<T>() => typeof(T) == typeof(Witness) ? WitnessOptions : Options;

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, WitnessOptions);

    public static T Parse<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Settings<T>())
                ?? throw new InvalidDataException("Expected a JSON object.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }
}

public static class Compare
{
    private static bool SameMap(Dictionary<string,int> a, Dictionary<string,int> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out int value) && value == kv.Value);

    public static bool Equal(Observation a, Observation b) =>
        SameMap(a.Values, b.Values) && SameMap(a.World, b.World)
        && a.Effects.SequenceEqual(b.Effects) && a.Failures.SequenceEqual(b.Failures);
}
