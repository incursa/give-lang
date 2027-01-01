// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>One synchronous, pure, independently bindable byte-prefix or record operation.
/// Its input cannot escape. Cancellation is observed between calls. A failure aborts the result.</summary>
public sealed record RecordContract(string Name, string Input, string Output, string Effect,
    string Ownership, string Failure, string Cancellation)
{
    public static RecordContract Create(string name, bool boundary)
    {
        if (!RangePlan.Qualified(name)) throw new InvalidDataException("Expected a qualified record operation.");
        return new(name, "bytes", "int", "pure", "borrowed-call", boundary ? "total" : "abort", "between-calls");
    }
}

/// <summary>A closed pure int graph. Filters retain the incoming value on nonzero.</summary>
public sealed record PipelineStage(string Kind, MapPlan Body, bool Checked = false)
{
    internal bool Valid => Kind is "map" or "filter" && Body is { Operation: null };

    internal StageDocument ToDocument() => new(Kind, JsonElement.Parse(Body.Write()),
        Checked ? "checked-i32" : "wrap-i32");
}

internal sealed record StageDocument(string Kind, JsonElement Body, string Arithmetic)
{
    public PipelineStage Read() => new(Kind, MapPlan.Read(Encoding.UTF8.GetBytes(Body.GetRawText())),
        Arithmetic switch
        {
            "checked-i32" => true,
            "wrap-i32" => false,
            _ => throw new InvalidDataException("Expected checked-i32 or wrap-i32.")
        });
}

/// <summary>Ordered record stages followed by a checked sum or fixed histogram.
/// Take counts surviving items across the whole invocation, never per partition.</summary>
public sealed class PipelinePlan
{
    public const int MaxStages = 32;
    public RangePlan Range { get; }
    public RecordContract Decode { get; }
    public ImmutableArray<PipelineStage> Stages { get; }
    public int? Take { get; }
    public string Reduction { get; }
    public int Bins { get; }
    private readonly bool legacy;
    public bool ExplicitArithmetic { get; private init; }

    /// <summary>May a host combine checked per-partition results without changing
    /// the ordered reduction? The host still has to establish independent record
    /// boundaries, honest pure providers, and input-order failure selection.</summary>
    public bool CanCombinePartitions(long recordBound)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordBound);
        // Take is global. For sums the worst negative contribution is -2^31
        // per record. Histogram counts grow by at most one per record.
        return Take == null && (Reduction == "histogram" || recordBound <= 1L << 32);
    }

    /// <summary>Retain every arithmetic choice, including intentionally all-wrapping pipelines.</summary>
    public static PipelinePlan Explicit(RangePlan range, string decode, ImmutableArray<PipelineStage> stages,
        int? take, string reduction, int bins) =>
        new(range, decode, stages, take, reduction, bins) { ExplicitArithmetic = true };

    // Keep v1 bytes stable, including field order, for the original two shapes.
    public PipelinePlan(RangePlan range, string decode, MapPlan? filter, MapPlan map, string reduction, int bins)
        : this(range, decode, filter == null ? [new("map", map)] : [new("filter", filter), new("map", map)],
            null, reduction, bins) => legacy = true;

    public PipelinePlan(RangePlan range, string decode, ImmutableArray<PipelineStage> stages,
        int? take, string reduction, int bins)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (stages.IsDefaultOrEmpty || stages.Length > MaxStages || take < 0 ||
            stages.Any(s => s is not { Valid: true }) ||
            !stages.Any(s => s.Kind == "map"))
            throw new InvalidDataException("Expected 1..32 closed integer stages including a map, and a nonnegative limit.");
        if (reduction == "sum" ? bins != 1 : reduction != "histogram" || bins is < 1 or > 65536)
            throw new InvalidDataException("Expected sum with one bin or histogram with 1..65536 bins.");
        if (range.Reset == range.Cut || decode == range.Reset || decode == range.Cut)
            throw new InvalidDataException("Reset, cut and decode require distinct names.");
        Range = range;
        Decode = RecordContract.Create(decode, false);
        Stages = stages;
        ExplicitArithmetic = stages.Any(s => s.Checked);
        Take = take;
        Reduction = reduction;
        Bins = bins;
    }

    private const string V1 = "monad.pipeline.v1", V2 = "monad.pipeline.v2", V3 = "monad.pipeline.v3";
    private const int Limit = 3 << 20;
    private sealed record Wire(string Schema, JsonElement Range, RecordContract Reset, RecordContract Cut,
        RecordContract Decode, JsonElement? Filter, JsonElement Map, string Reduction, int Bins);
    private sealed record StageWire(string Kind, JsonElement Body);
    private sealed record Sequence<T>(string Schema, JsonElement Range, RecordContract Reset, RecordContract Cut,
        RecordContract Decode, T[] Stages, int? Take, string Reduction, int Bins);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        var range = JsonElement.Parse(Range.Write());
        var reset = RecordContract.Create(Range.Reset, true);
        var cut = RecordContract.Create(Range.Cut, true);
        static JsonElement Body(PipelineStage stage) => JsonElement.Parse(stage.Body.Write());
        string text = legacy
            ? JsonSerializer.Serialize(new Wire(V1, range, reset, cut, Decode,
                Stages.Length == 2 ? Body(Stages[0]) : null, Body(Stages[^1]), Reduction, Bins), Json)
            : ExplicitArithmetic
            ? JsonSerializer.Serialize(new Sequence<StageDocument>(V3, range, reset, cut, Decode,
                [.. Stages.Select(s => s.ToDocument())], Take, Reduction, Bins), Json)
            : JsonSerializer.Serialize(new Sequence<StageWire>(V2, range, reset, cut, Decode,
                [.. Stages.Select(s => new StageWire(s.Kind, Body(s)))], Take, Reduction, Bins), Json);
        if (Encoding.UTF8.GetByteCount(text) > Limit) throw new InvalidDataException("Pipeline exceeds 3 MiB.");
        return text;
    }

    public static PipelinePlan Read(ReadOnlySpan<byte> input)
    {
        if (input.Length > Limit) throw new InvalidDataException("Pipeline exceeds 3 MiB.");
        static byte[] Bytes(JsonElement value) => Encoding.UTF8.GetBytes(value.GetRawText());
        static MapPlan Body(JsonElement value) => MapPlan.Read(Bytes(value));
        static RangePlan Bind(JsonElement element, RecordContract reset, RecordContract cut, RecordContract decode)
        {
            var range = RangePlan.Read(Bytes(element));
            if (reset != RecordContract.Create(range.Reset, true) || cut != RecordContract.Create(range.Cut, true) ||
                decode != RecordContract.Create(decode.Name, false))
                throw new InvalidDataException("Inconsistent operation contracts.");
            return range;
        }
        try
        {
            var root = JsonElement.Parse(input);
            if (root.TryGetProperty("schema", out var schema))
            {
                if (schema.GetString() == V1)
                {
                    var doc = root.Deserialize<Wire>(Json)!;
                    return new PipelinePlan(Bind(doc.Range, doc.Reset, doc.Cut, doc.Decode), doc.Decode.Name,
                        doc.Filter is { } filter ? Body(filter) : null, Body(doc.Map), doc.Reduction, doc.Bins);
                }
                if (schema.GetString() == V3)
                {
                    var doc = root.Deserialize<Sequence<StageDocument>>(Json)!;
                    if (doc.Stages.Length is < 1 or > MaxStages || doc.Stages.Any(s => s == null))
                        throw new InvalidDataException("Expected 1..32 stage objects.");
                    return Explicit(Bind(doc.Range, doc.Reset, doc.Cut, doc.Decode), doc.Decode.Name,
                        [.. doc.Stages.Select(s => s.Read())], doc.Take, doc.Reduction, doc.Bins);
                }
                if (schema.GetString() == V2)
                {
                    var doc = root.Deserialize<Sequence<StageWire>>(Json)!;
                    if (doc.Stages.Length is < 1 or > MaxStages || doc.Stages.Any(s => s == null))
                        throw new InvalidDataException("Expected 1..32 stage objects.");
                    return new PipelinePlan(Bind(doc.Range, doc.Reset, doc.Cut, doc.Decode), doc.Decode.Name,
                        [.. doc.Stages.Select(s => new PipelineStage(s.Kind, Body(s.Body)))],
                        doc.Take, doc.Reduction, doc.Bins);
                }
            }
            throw new InvalidDataException("Expected monad.pipeline.v1, v2 or v3.");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Invalid pipeline document.", error);
        }
    }
}
