// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Explicit publication of an owned record. The declared signature must
/// match the verified body, including layout, field order and unit identity.</summary>
public sealed record EntryRecordResult(string Name, ImmutableArray<string> Inputs, string Output);

/// <summary>One closed set of bodies with explicit public entry points. The document
/// carries no analysis decisions, live request data or binding authority.</summary>
public sealed partial class EntryPackage
{
    public static int MaxBytes => Array.MaxLength;
    // Every serialized step includes at least these property names, even
    // before counting values. Avoid materializing impossible host expansions.
    public static int MaxExpansionSteps => MaxBytes / "activityidformnametypeinputsguardsafter"u8.Length;
    private const string Schema = "give.entries.v1";
    public ScalarComposition? Library => registry.Library;
    public EntryProof Prove(string name) => registry.Prove(Analyze(name).Name);
    public ImmutableArray<NamedPlan> Definitions { get; }
    public ImmutableArray<string> Exports { get; }
    public ImmutableDictionary<string, EntryRecordResult> RecordResults { get; }
    private readonly EntryRegistry registry;

    public EntryPackage(ImmutableArray<NamedPlan> definitions, ImmutableArray<string> exports,
        EntryPackage? previous = null, ScalarComposition? library = null)
        : this(definitions, exports, previous, library, []) { }

    public EntryPackage(ImmutableArray<NamedPlan> definitions, ImmutableArray<string> exports,
        EntryPackage? previous, ScalarComposition? library, ImmutableArray<EntryRecordResult> recordResults)
    {
        if (exports.IsDefaultOrEmpty ||
            exports.Distinct(StringComparer.Ordinal).Count() != exports.Length)
            throw new InvalidDataException("Expected distinct public entry names.");
        registry = previous == null || !ReferenceEquals(previous.Library, library)
            ? new(definitions, library) : previous.registry.Update(definitions);
        if (recordResults.IsDefault || recordResults.Length > exports.Length)
            throw new InvalidDataException("Invalid record result contracts.");
        var contracts = ImmutableDictionary.CreateBuilder<string, EntryRecordResult>(StringComparer.Ordinal);
        foreach (var result in recordResults)
            if (result == null || !EntryRegistry.Qualified(result.Name) || !contracts.TryAdd(result.Name, result))
                throw new InvalidDataException("Expected distinct qualified record result contracts.");
        RecordResults = contracts.ToImmutable();
        int found = 0;
        foreach (string export in exports)
        {
            if (export == null) throw new InvalidDataException("Missing public entry name.");
            if (RecordResults.TryGetValue(export, out var contract)) found++;
            registry.Root(export, contract);
        }
        if (found != RecordResults.Count)
            throw new InvalidDataException("A record result contract must name an exported entry.");
        Definitions = [.. definitions.OrderBy(d => d.Name, StringComparer.Ordinal)];
        Exports = [.. exports.Order(StringComparer.Ordinal)];
    }

    public EntrySummary Analyze(string name) => Exports.Contains(name, StringComparer.Ordinal)
        ? registry.Analyze(name) : throw new InvalidDataException($"Unknown or private entry '{name}'.");

    public ImmutableDictionary<string, LinkedEntry> Link(ImmutableArray<string> entries,
        ImmutableArray<HostBinding> providers)
    {
        if (entries.IsDefault) throw new InvalidDataException("Missing entry names.");
        foreach (var entry in entries) Analyze(entry);
        return HostBoundary.Link(registry, entries, providers, RecordResults);
    }

    private const string LinkedSchema = "give.entries.v2";
    private const string ProductSchema = "give.entries.v3";
    public const string TextSchema = "give.entries.v4";
    public const string FormatSchema = "give.entries.v5";
    public const string ViewSchema = "give.entries.v6";
    public const string IterationSchema = "give.entries.v7";
    public const string BlockSchema = "give.entries.v8";
    public const string RecordSchema = "give.entries.v9";
    public const string PrimitiveSchema = "give.entries.v10";
    public const string CharacterSchema = "give.entries.v11";
    public const string RecoverySchema = "give.entries.v12";
    public const string BytesSchema = "give.entries.v13";
    public bool HasByteConstants => registry.HasByteConstants;
    public const string LinesSchema = "give.entries.v14";
    public bool HasLineConstants => registry.HasLineConstants;
    public const string CountedRangeSchema = "give.entries.v20";
    public bool UsesCountedRanges => registry.UsesCountedRanges;
    public const string ForeignFieldSchema = "give.entries.v19";
    public bool UsesForeignFields => registry.UsesForeignFields;
    public const string FoldSchema = "give.entries.v18";
    public bool UsesRetainedFolds => registry.UsesRetainedFolds;
    public const string LengthSchema = "give.entries.v17";
    public bool UsesArrayLengths => registry.UsesArrayLengths;
    public const string TextRangeSchema = "give.entries.v16";
    public bool UsesTextRanges => registry.UsesTextRanges;
    public const string ColumnsSchema = "give.entries.v15";
    public bool UsesColumns => registry.UsesColumns;
    public int ConstantBytes => registry.ConstantBytes;
    public bool UsesRecovery => registry.UsesRecovery;
    public bool UsesCharacters => registry.UsesCharacters;
    public bool UsesPrimitives => registry.UsesPrimitives;
    public const string WideSchema = "give.entries.wide.v1";
    public const string SupportedSchemas = $"{Schema} through {CountedRangeSchema} or {WideSchema}";
    public int TextBytes => registry.TextBytes;
    /// <summary>Recognizes the envelope. Read still validates its contents and exact version.</summary>
    public static bool IsSupportedSchema(string? schema) => schema is
        Schema or LinkedSchema or ProductSchema or TextSchema or FormatSchema or ViewSchema or
        IterationSchema or BlockSchema or RecordSchema or PrimitiveSchema or CharacterSchema or
        RecoverySchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema or FoldSchema or ForeignFieldSchema or CountedRangeSchema or WideSchema;

    // A change in owner on a nested field requires this reader even
    // for dormant bodies, wide records and programs that also use folds.
    public string Version => UsesCountedRanges ? CountedRangeSchema : UsesForeignFields ? ForeignFieldSchema :
        !UsesRetainedFolds && !UsesArrayLengths && !UsesTextRanges && !UsesColumns && !HasLineConstants && !HasByteConstants && !UsesRecovery && !UsesCharacters && !UsesPrimitives && RecordResults.Count == 0 && !registry.UsesBlocks && registry.UsesWideRecords
        ? WideSchema : OperationsVersion;
    /// <summary>The operation profile independent of the record layout budget.</summary>
    public string OperationsVersion => UsesCountedRanges ? CountedRangeSchema : UsesRetainedFolds ? FoldSchema : UsesArrayLengths ? LengthSchema : UsesTextRanges ? TextRangeSchema : UsesColumns ? ColumnsSchema : HasLineConstants ? LinesSchema : HasByteConstants ? BytesSchema : UsesRecovery ? RecoverySchema : UsesCharacters ? CharacterSchema : UsesPrimitives ? PrimitiveSchema : RecordResults.Count > 0 ? RecordSchema : registry.UsesBlocks ? BlockSchema : registry.UsesIteration ? IterationSchema : registry.UsesLocalViews ? ViewSchema :
        registry.UsesLongFormat ? FormatSchema : registry.HasTextConstants ? TextSchema :
        registry.UsesLocalProducts ? ProductSchema : Library == null ? Schema : LinkedSchema;
    private sealed record Wire(string Schema, string[] Exports, JsonElement[] Bodies,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Library = default,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement RecordResults = default);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public byte[] Write() => Encode(MaxBytes, out var reason) ?? throw new InvalidDataException(reason);

    /// <summary>Write canonical bytes subject to the caller's optional deployment budget.</summary>
    public bool TryWrite([NotNullWhen(true)] out byte[]? bytes, int? maxBytes = null)
    {
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        bytes = Encode(maxBytes ?? MaxBytes, out _);
        return bytes != null;
    }

    private byte[]? Encode(int limit, out string? reason)
    {
        reason = null;
        var bodies = new List<JsonElement>();
        long size = 0;
        foreach (var definition in Definitions)
        {
            var body = JsonElement.Parse(PlanDocument.WriteEntry(definition));
            size += JsonSerializer.SerializeToUtf8Bytes(body).Length;
            if (size > limit)
            {
                reason = $"Package exceeds {limit} bytes. Encoded bodies need at least {size} bytes.";
                return null;
            }
            bodies.Add(body);
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Wire(
            Version, [.. Exports], [.. bodies],
            Library == null ? default : JsonElement.Parse(Library.Write()),
            RecordResults.Count == 0 ? default : JsonSerializer.SerializeToElement(
                RecordResults.Values.OrderBy(r => r.Name, StringComparer.Ordinal), Options)), Options);
        if (bytes.Length <= limit) return bytes;
        reason = $"Package exceeds {limit} bytes. Received {bytes.Length} bytes.";
        return null;
    }

    // Only the closed application envelope is needed by a reflection-free player.
    [JsonSerializable(typeof(Wire), GenerationMode = JsonSourceGenerationMode.Metadata)]
    private sealed partial class EnvelopeJson : JsonSerializerContext;
    private static readonly Lazy<EnvelopeJson> Generated = new(() => new(new(Options)));

    public static EntryPackage Read(ReadOnlySpan<byte> bytes) => Read(bytes, MaxBytes);

    public static EntryPackage Read(ReadOnlySpan<byte> bytes, int limit)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        try
        {
            if (bytes.Length > limit) throw new InvalidDataException($"Package exceeds {limit} bytes. Received {bytes.Length} bytes.");
            PlanDocument.CheckEncoding(bytes);
            var envelope = JsonSerializer.IsReflectionEnabledByDefault
                ? JsonSerializer.Deserialize<Wire>(bytes, Options)
                : JsonSerializer.Deserialize(bytes, Generated.Value.Wire);
            if (envelope is not
                { Bodies.Length: > 0, Exports.Length: > 0 } doc ||
                !IsSupportedSchema(doc.Schema))
                throw new InvalidDataException($"Invalid entry package. Expected {SupportedSchemas}.");
            var definitions = ImmutableArray.CreateBuilder<NamedPlan>();
            foreach (var item in doc.Bodies)
            {
                var plans = PlanDocument.Read(System.Text.Encoding.UTF8.GetBytes(item.GetRawText()));
                if (plans.Length != 1) throw new InvalidDataException("Expected one definition per body.");
                definitions.Add(plans[0]);
            }
            if (doc.Library.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
                throw new InvalidDataException("Invalid scalar library.");
            bool results = doc.Schema == RecordSchema ||
                doc.Schema is PrimitiveSchema or CharacterSchema or RecoverySchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema or FoldSchema or ForeignFieldSchema or CountedRangeSchema && doc.RecordResults.ValueKind != JsonValueKind.Undefined;
            if (results
                ? doc.RecordResults.ValueKind != JsonValueKind.Array ||
                  doc.RecordResults.GetArrayLength() < 1 || doc.RecordResults.GetArrayLength() > doc.Exports.Length
                : doc.RecordResults.ValueKind != JsonValueKind.Undefined)
                throw new InvalidDataException("Record result contracts require a supported record result profile.");
            if (!JsonSerializer.IsReflectionEnabledByDefault &&
                (doc.Library.ValueKind != JsonValueKind.Undefined || results))
                throw new InvalidDataException("The closed player accepts no scalar library or record exports.");
            var package = JsonSerializer.IsReflectionEnabledByDefault
                ? new EntryPackage(definitions.ToImmutable(), [.. doc.Exports], null,
                doc.Library.ValueKind == JsonValueKind.Undefined ? null :
                    ScalarComposition.Read(System.Text.Encoding.UTF8.GetBytes(doc.Library.GetRawText())),
                results ? doc.RecordResults.Deserialize<ImmutableArray<EntryRecordResult>>(Options) : [])
                : new EntryPackage(definitions.ToImmutable(), [.. doc.Exports]);
            if (package.Version != doc.Schema) throw new InvalidDataException("Wrong entry package schema for its definitions and library.");
            return package;
        }
        catch (JsonException e) { throw new InvalidDataException("Malformed entry package.", e); }
    }
}
