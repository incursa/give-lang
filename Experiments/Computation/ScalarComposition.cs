// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

public sealed record ScalarPart(string Name, ScalarPlan Plan, string? InputModule = null, string? OutputModule = null);
public sealed record ScalarEntry(string Name, ImmutableArray<string> Calls);
public sealed record ScalarPartSummary(string? Input, string Output, int Slots, int Checks, int Proven);

/// <summary>A closed set of independently validated scalar bodies and named entry paths.
/// Calls address parts only, so even repeated calls form a bounded nonrecursive path.
/// Linking checks interfaces without forcing proofs, expanding bodies or running code.</summary>
public sealed class ScalarComposition
{
    public const string Schema = "give.composition.v1";
    public const string ModuleSchema = "give.composition.v2";
    public const string TextSchema = "give.composition.v3";
    public const string FormatSchema = "give.composition.v4";
    public const string IterationSchema = "give.composition.v5";
    public const string BlockSchema = "give.composition.v6";
    public const string PrimitiveSchema = "give.composition.v7";
    public const string CharacterSchema = "give.composition.v8";
    public const string BytesSchema = "give.composition.v9";
    public bool HasByteConstants { get; }
    public const string LinesSchema = "give.composition.v10";
    public bool HasLineConstants { get; }
    public const string CountedRangeSchema = "give.composition.v14";
    public bool UsesCountedRanges { get; }
    public const string LengthSchema = "give.composition.v13";
    public bool UsesArrayLengths { get; }
    public const string TextRangeSchema = "give.composition.v12";
    public bool UsesTextRanges { get; }
    public const string ColumnsSchema = "give.composition.v11";
    public bool UsesColumns { get; }
    public int ConstantBytes { get; }
    public bool UsesCharacters { get; }
    public bool UsesPrimitives { get; }
    public bool UsesBlocks { get; }
    public const string WideSchema = "give.composition.wide.v1";
    public bool UsesWideRecords { get; }
    public bool UsesIteration { get; }
    internal bool UsesLongFormat { get; }
    public int TextBytes { get; }
    public bool HasTextConstants { get; }
    public ImmutableDictionary<string, ScalarPart> Definitions { get; }
    public string Version => UsesCountedRanges ? CountedRangeSchema : UsesArrayLengths ? LengthSchema : UsesTextRanges ? TextRangeSchema : UsesColumns ? ColumnsSchema : HasLineConstants ? LinesSchema : HasByteConstants ? BytesSchema : UsesCharacters ? CharacterSchema : UsesPrimitives ? PrimitiveSchema : UsesBlocks ? BlockSchema : UsesWideRecords ? WideSchema : UsesIteration ? IterationSchema :
        UsesLongFormat ? FormatSchema : HasTextConstants ? TextSchema :
        Definitions.Values.Any(d => d.InputModule != null || d.OutputModule != null)
        ? ModuleSchema : Schema;
    public const int MaxBytes = 16 << 20;
    public const int MaxParts = 256, MaxEntries = 256, MaxCalls = 64;
    public ImmutableDictionary<string, ScalarPlan> Parts { get; }
    public ImmutableDictionary<string, ScalarEntry> Entries { get; }

    private readonly ImmutableDictionary<string, Lazy<CompositionProof>> proofs;
    public CompositionProof Analyze(string entry) => proofs[Entry(entry).Name].Value;

    private ScalarComposition(ImmutableDictionary<string, ScalarPart> parts,
        ImmutableDictionary<string, ScalarEntry> entries)
    {
        Definitions = parts;
        Parts = parts.ToImmutableDictionary(p => p.Key, p => p.Value.Plan, StringComparer.Ordinal);
        UsesWideRecords = Parts.Values.Any(p => p.UsesWideRecords);
        UsesCharacters = Parts.Values.Any(p => p.UsesCharacters);
        UsesPrimitives = Parts.Values.Any(p => p.UsesPrimitives);
        UsesBlocks = Parts.Values.Any(p => p.UsesBlocks);
        UsesIteration = Parts.Values.Any(p => p.UsesIteration);
        UsesLongFormat = Parts.Values.Any(p => p.UsesLongFormat);
        HasByteConstants = Parts.Values.Any(p => p.HasByteConstants);
        UsesCountedRanges = Parts.Values.Any(p => p.UsesCountedRanges);
        UsesArrayLengths = Parts.Values.Any(p => p.UsesArrayLengths);
        UsesTextRanges = Parts.Values.Any(p => p.UsesTextRanges);
        UsesColumns = Parts.Values.Any(p => p.UsesColumns);
        HasLineConstants = Parts.Values.Any(p => p.HasLineConstants);
        HasTextConstants = Parts.Values.Any(p => p.HasTextConstants);
        TextBytes = TextConstants.Total(Parts.Values.Sum(p => (long)p.TextBytes));
        ConstantBytes = ByteConstant.Total(Parts.Values.Sum(p => (long)p.ConstantBytes));
        Entries = entries;
        proofs = entries.Keys.ToImmutableDictionary(k => k,
            k => new Lazy<CompositionProof>(() => new(this, k, [], new())), StringComparer.Ordinal);
    }

    internal static bool ModulePin(ReadOnlySpan<char> pin) => pin.Length == 64 &&
        !pin.ContainsAnyExcept("0123456789abcdef");

    private static bool ValidOrigin(string? type, string? origin) => origin == null ||
        type?.StartsWith("record.", StringComparison.Ordinal) == true && ModulePin(origin);

    public static ScalarComposition Create(ImmutableArray<ScalarPart> parts, ImmutableArray<ScalarEntry> entries)
    {
        if (parts.IsDefaultOrEmpty || parts.Length > MaxParts ||
            entries.IsDefaultOrEmpty || entries.Length > MaxEntries)
            throw new InvalidDataException("Expected 1..256 scalar parts and 1..256 entries.");

        var bodies = ImmutableDictionary.CreateBuilder<string, ScalarPart>(StringComparer.Ordinal);
        foreach (var part in parts)
            if (part?.Plan is null || !Qualified(part.Name) || !ValidOrigin(part.Plan.Input, part.InputModule) ||
                !ValidOrigin(part.Plan.Output, part.OutputModule) || !bodies.TryAdd(part.Name, part))
                throw new InvalidDataException("Expected distinct scalar parts with valid names and plans.");

        var routes = ImmutableDictionary.CreateBuilder<string, ScalarEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || !Qualified(entry.Name) || !routes.TryAdd(entry.Name, entry) ||
                entry.Calls.IsDefaultOrEmpty || entry.Calls.Length > MaxCalls)
                throw new InvalidDataException("Expected distinct named entries with 1..64 calls each.");
            ScalarPart? previous = null;
            foreach (string name in entry.Calls)
            {
                if (!Qualified(name) || !bodies.TryGetValue(name, out var part))
                    throw new InvalidDataException($"Unresolved scalar part in '{entry.Name}'.");
                if (previous != null && (part.Plan.Input != previous.Plan.Output || part.InputModule != previous.OutputModule))
                    throw new InvalidDataException($"Cannot pass {previous.Plan.Output} to '{name}' in '{entry.Name}'. Check type and module identity.");
                previous = part;
            }
        }
        return new(bodies.ToImmutable(), routes.ToImmutable());
    }

    internal static bool Qualified(string? name) => name is { Length: > 0 and <= 200 } &&
        name.Split('.').All(piece => piece.Length != 0 && (piece[0] == '_' || char.IsAsciiLetter(piece[0]))
            && piece.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)));

    public ScalarEntry Entry(string name) => name != null && Entries.TryGetValue(name, out var entry)
        ? entry : throw new InvalidDataException("Unknown composition entry.");

    public string? Input(string entry) => Parts[Entry(entry).Calls[0]].Input;
    public string Output(string entry) => Parts[Entry(entry).Calls[^1]].Output;

    // Record identity between retained calls includes the optional module pin.
    // '@' is outside the field and type identifier alphabet.
    public string? InputPort(string entry)
    {
        var part = Definitions[Entry(entry).Calls[0]];
        return part.InputModule == null ? part.Plan.Input : part.Plan.Input + "@" + part.InputModule;
    }

    public string OutputPort(string entry)
    {
        var part = Definitions[Entry(entry).Calls[^1]];
        return part.OutputModule == null ? part.Plan.Output : part.Plan.Output + "@" + part.OutputModule;
    }

    /// <summary>Forces just this part's lazy proof, with no assumptions about callers.
    /// Slots include fold bodies once. Checks count analyzed sites, not runtime visits.</summary>
    public ScalarPartSummary Summary(string part)
    {
        if (part == null || !Parts.TryGetValue(part, out var plan))
            throw new InvalidDataException("Unknown composition part.");
        var checks = plan.Proof.Checks;
        return new(plan.Input, plan.Output, plan.Body.Steps.Length + plan.Functions.Values.Sum(p => p.Steps.Length),
            checks.Length, checks.Count(d => d.Proven));
    }

    private sealed record WirePart(string Name, JsonElement Plan, string? InputModule = null, string? OutputModule = null);
    private sealed record Document(string Schema, WirePart[] Parts, ScalarEntry[] Entries);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartObject();
        writer.WriteString("schema", Version);
        writer.WriteStartArray("parts");
        foreach (var (name, plan) in Parts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            if (Definitions[name].InputModule is { } input) writer.WriteString("inputModule", input);
            if (Definitions[name].OutputModule is { } output) writer.WriteString("outputModule", output);
            // Only the checked scalar writer supplies this embedded document.
            writer.WritePropertyName("plan");
            writer.WriteRawValue(plan.Write(), skipInputValidation: true);
            writer.WriteEndObject();
            CheckSize(writer.BytesCommitted + writer.BytesPending);
        }
        writer.WriteEndArray();
        writer.WritePropertyName("entries");
        JsonSerializer.Serialize(writer, Entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal), Json);
        writer.WriteEndObject();
        writer.Flush();
        CheckSize(bytes.WrittenCount);
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    private static void CheckSize(long count)
    {
        if (count > MaxBytes) throw new InvalidDataException("Composition exceeds 16 MiB.");
    }

    public static ScalarComposition Read(ReadOnlySpan<byte> bytes)
    {
        CheckSize(bytes.Length);
        PlanDocument.CheckEncoding(bytes);
        try
        {
            if (JsonSerializer.Deserialize<Document>(bytes, Json) is not
                { Schema: Schema or ModuleSchema or TextSchema or FormatSchema or IterationSchema or BlockSchema or PrimitiveSchema or CharacterSchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema or CountedRangeSchema or WideSchema, Parts.Length: >= 1 and <= MaxParts, Entries.Length: >= 1 and <= MaxEntries } doc)
                throw new InvalidDataException("Expected a scalar composition with give.composition.v1 through v13 or give.composition.wide.v1.");
            var parts = ImmutableArray.CreateBuilder<ScalarPart>(doc.Parts.Length);
            foreach (var item in doc.Parts)
            {
                if (item is not { Plan.ValueKind: JsonValueKind.Object })
                    throw new InvalidDataException("Expected an embedded scalar plan.");
                parts.Add(new(item.Name, ScalarPlan.Read(Encoding.UTF8.GetBytes(item.Plan.GetRawText())),
                    item.InputModule, item.OutputModule));
            }
            var application = Create(parts.MoveToImmutable(), [.. doc.Entries]);
            if (doc.Schema != application.Version) throw new InvalidDataException("Wrong schema for the composition and its scalar features.");
            return application;
        }
        catch (JsonException e) { throw new InvalidDataException("Malformed scalar composition.", e); }
    }
}
