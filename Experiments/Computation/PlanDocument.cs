// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

public sealed record NamedPlan(string Name, Plan Plan);

/// <summary>The versioned wire document contains no source paths, provider
/// instances or backend bindings. Redundant order evidence is checked on input.</summary>
/// <remarks>Form and effect labels use exact lower camel case. Names and
/// resource keys must round-trip as well-formed UTF-16 without replacement.</remarks>
public static partial class PlanDocument
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // JsonElement can defer transcoding invalid bytes until GetRawText.
    // Reject them at the outer boundary, with an offset in the supplied file.
    internal static void CheckEncoding(ReadOnlySpan<byte> bytes)
    {
        try { Utf8.GetCharCount(bytes); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException($"Invalid UTF-8 at byte offset {error.Index}.", error);
        }
    }

    // The JSON writer would replace unpaired surrogates, potentially
    // collapsing distinct host names or resource keys into one identity.
    internal static void CheckIdentifier(string value)
    {
        try { _ = Utf8.GetByteCount(value); }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException($"Invalid plan identifier at UTF-16 offset {error.Index}.", error);
        }
    }

    private const string Schema = "monad.computation.v1";
    private const string SharedSchema = "monad.computation.v2";
    private const string TextSchema = "monad.computation.v3";
    private const string BytesSchema = "monad.computation.v4";
    private const string LinesSchema = "monad.computation.v5";
    private const string ColumnsSchema = "monad.computation.v6";
    private const string TextRangeSchema = "monad.computation.v7";
    private const string LengthSchema = "monad.computation.v8";
    private static string Version(ImmutableArray<NamedPlan> exports, bool generic) =>
        !generic && exports.Any(e => e.Plan.UsesArrayLengths) ? LengthSchema :
        !generic && exports.Any(e => e.Plan.UsesTextRanges) ? TextRangeSchema :
        !generic && exports.Any(e => e.Plan.UsesColumns) ? ColumnsSchema :
        exports.Any(e => e.Plan.HasLineConstants) ? LinesSchema :
        exports.Any(e => e.Plan.HasByteConstants) ? BytesSchema :
        exports.Any(e => e.Plan.HasTextConstants) ? TextSchema :
        exports.Any(e => e.Plan.Steps.Any(s => !s.Activity.Groups.IsDefault)) ? SharedSchema : Schema;

    // The writer projects the verified plans directly. The reader accepts
    // only the wire fields and reconstructs each Plan through Plan.Create.
    private sealed record Output(string Schema, ImmutableArray<NamedPlan> Exports);
    private sealed record Document(string Schema, Export[] Exports);
    private sealed record Export(string Name, Description Plan);
    private sealed record Description(int Result, int[] Roots, Step[] Steps);

    // JsonStringEnumConverter accepts case variants and even combines comma-
    // separated names for non-Flags enums. The wire format uses one exact label.
    private sealed class Label<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<T, string> Names = Enum.GetValues<T>()
            .ToDictionary(v => v, v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()));
        private static readonly Dictionary<string, T> Values =
            Names.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value)
                ? value : throw new JsonException($"Expected a canonical {typeof(T).Name} label.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Names[value]);
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        // The document's byte identity must survive a change of host OS.
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new Label<Form>(), new Label<Effect>() }
    };

    [JsonSerializable(typeof(Output), GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Document), GenerationMode = JsonSourceGenerationMode.Metadata)]
    private sealed partial class PlanJson : JsonSerializerContext;
    private static readonly Lazy<PlanJson> Generated = new(() => new(new(Json)));

    internal const int MaxExports = 64;

    private static void CheckNames(IEnumerable<string?> names)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                throw new InvalidDataException("Expected distinct export names.");
            CheckIdentifier(name);
        }
        if (seen.Count is < 1 or > MaxExports) throw new InvalidDataException("Expected 1..64 exports.");
    }

    public static string Write(ImmutableArray<NamedPlan> exports) => Write(exports, generic: false);

    /// <summary>Explicit legacy v1..v5 scope. Application names are opaque
    /// producer data and carry no checked column or text range semantics.</summary>
    public static string WriteGeneric(ImmutableArray<NamedPlan> exports) => Write(exports, generic: true);

    public static string WriteEntry(NamedPlan definition) => Write([definition]);

    private static string Write(ImmutableArray<NamedPlan> exports, bool generic)
    {
        if (exports.IsDefault || exports.Any(item => item?.Plan == null))
            throw new InvalidDataException("Missing export or plan.");
        if (!generic && exports.Any(item => item.Plan.UninterpretedOperations))
            throw new InvalidDataException("Use WriteGeneric for uninterpreted operation names.");
        CheckNames(exports.Select(item => item.Name));
        TextConstants.Total(exports.Sum(e => (long)e.Plan.TextBytes));
        ByteConstant.Total(exports.Sum(e => (long)e.Plan.ConstantBytes));
        return JsonSerializer.Serialize(new Output(Version(exports, generic), exports), Generated.Value.Output);
    }

    public static ImmutableArray<NamedPlan> Read(ReadOnlySpan<byte> bytes) => Read(bytes, generic: false);

    /// <summary>Read a legacy v1..v5 application graph without reinterpreting
    /// producer-defined names as columns or text ranges. Never a fallback for a checked reader.</summary>
    public static ImmutableArray<NamedPlan> ReadGeneric(ReadOnlySpan<byte> bytes) => Read(bytes, generic: true);

    private static ImmutableArray<NamedPlan> Read(ReadOnlySpan<byte> bytes, bool generic)
    {
        CheckEncoding(bytes);
        var document = JsonSerializer.IsReflectionEnabledByDefault
            ? JsonSerializer.Deserialize<Document>(bytes, Json)
            : JsonSerializer.Deserialize(bytes, Generated.Value.Document);
        if (document == null || document.Schema is not (Schema or SharedSchema or TextSchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema))
            throw new InvalidDataException("Unsupported computation schema. Expected monad.computation.v1 through v8.");
        CheckNames(document.Exports.Select(e => e?.Name));
        var result = ImmutableArray.CreateBuilder<NamedPlan>(document.Exports.Length);
        foreach (var export in document.Exports)
        {
            var data = export.Plan;
            if (data.Steps.Length < 1 || data.Steps.Any(s => s?.Activity == null))
                throw new InvalidDataException($"Invalid steps for {export.Name}.");
            ImmutableArray<Activity> activities = [.. data.Steps.Select(s => s.Activity)];
            var plan = Plan.Create(activities, data.Result);
            if (!plan.Roots.SequenceEqual(data.Roots) ||
                plan.Steps.Where((step, i) => step.Previous != data.Steps[i].Previous ||
                    step.Predecessors.IsDefault != data.Steps[i].Predecessors.IsDefault ||
                    !step.Predecessors.AsSpan().SequenceEqual(data.Steps[i].Predecessors.AsSpan())).Any())
                throw new InvalidDataException($"Inconsistent roots or ordered predecessors for {export.Name}.");
            result.Add(new(export.Name, generic ? plan.AsGeneric() : plan));
        }
        var plans = result.MoveToImmutable();
        TextConstants.Total(plans.Sum(e => (long)e.Plan.TextBytes));
        ByteConstant.Total(plans.Sum(e => (long)e.Plan.ConstantBytes));
        if (document.Schema != Version(plans, generic)) throw new InvalidDataException("Plan schema does not match the retained operations or constants.");
        return plans;
    }
}
