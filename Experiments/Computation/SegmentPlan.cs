// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

public sealed record SegmentSlice(int Offset, int Length);

/// <summary>Borrowed byte slices reduced to one signed integer each. Filters preserve
/// the original segment ordinal. Take limits outputs, never source slices.</summary>
public sealed class SegmentPlan
{
    public const string Schema = "give.segments.v1";
    public const string Contract = "Give.Segments.Fixed.v1";
    public const string SchemaV2 = "give.segments.v2";
    public const string PacketContract = "Give.Segments.Packets.v1";
    public string Framing { get; }
    public SegmentSlice? Slice { get; }
    public bool CheckedPredicate { get; }
    public string Reduction { get; }
    private readonly bool legacy;
    public int Width { get; }
    public MapPlan? Predicate { get; }
    public ImmutableArray<PipelineStage> Stages { get; }
    public int? Take { get; }

    // The largest unsigned byte sum is 255 * 2^20, which fits a signed int.
    public SegmentPlan(int width, MapPlan? predicate, ImmutableArray<PipelineStage> stages, int? take)
        : this(Contract, width, null, predicate == null ? "sumBytes" : "countWhere", predicate, false, stages, take)
        => legacy = true;

    public SegmentPlan(string framing, int width, SegmentSlice? slice, string reduction,
        MapPlan? predicate, bool checkedPredicate, ImmutableArray<PipelineStage> stages, int? take)
    {
        if (framing is not (Contract or PacketContract) ||
            (slice != null && (slice.Offset < 0 || slice.Length < 0 || (long)slice.Offset + slice.Length > width)) ||
            (predicate == null ? checkedPredicate || reduction is not ("sumBytes" or "lengths") : reduction != "countWhere"))
            throw new InvalidDataException("Invalid segment framing, slice or reduction.");
        Framing = framing;
        Slice = slice;
        CheckedPredicate = checkedPredicate;
        Reduction = reduction;
        if (width is < 1 or > 1_048_576 || predicate?.Operation != null ||
            stages.IsDefault || stages.Length > PipelinePlan.MaxStages ||
            stages.Any(s => s is not { Valid: true }) || take < 0)
            throw new InvalidDataException("Invalid segment plan.");
        Width = width;
        Predicate = predicate;
        Stages = stages;
        Take = take;
    }

    private sealed record Document(string Schema, string Contract, string Ownership, string Tail,
        int Width, string Reduction, JsonElement? Predicate, StageDocument[] Stages, int? Take, string Output);
    private sealed record Extended(string Schema, string Contract, string Ownership, string Tail,
        int Width, string Reduction, JsonElement? Predicate, StageDocument[] Stages, int? Take, string Output,
        SegmentSlice? Slice, string? PredicateArithmetic);
    private const int Limit = 3 << 20;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        JsonElement? predicate = Predicate == null ? null : JsonElement.Parse(Predicate.Write());
        StageDocument[] stages = [.. Stages.Select(s => s.ToDocument())];
        string json = legacy
            ? JsonSerializer.Serialize(new Document(Schema, Contract, "borrowed-call", "reject-demanded",
                Width, Reduction, predicate, stages, Take, "indexed"), Options)
            : JsonSerializer.Serialize(new Extended(SchemaV2, Framing, "borrowed-call", "reject-demanded",
                Width, Reduction, predicate, stages, Take, "indexed", Slice,
                Predicate == null ? null : CheckedPredicate ? "checked-i32" : "wrap-i32"), Options);
        if (Encoding.UTF8.GetByteCount(json) > Limit) throw new InvalidDataException("Segment plan exceeds 3 MiB.");
        return json;
    }

    public static SegmentPlan Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > Limit) throw new InvalidDataException("Segment plan exceeds 3 MiB.");
        try
        {
            var root = JsonElement.Parse(bytes);
            if (root.TryGetProperty("schema", out var version) && version.GetString() == SchemaV2)
            {
                var wire = root.Deserialize<Extended>(Options);
                if (wire is not { Schema: SchemaV2, Ownership: "borrowed-call", Tail: "reject-demanded", Output: "indexed" }
                    || wire.Stages.Length > PipelinePlan.MaxStages || wire.Stages.Any(s => s == null)
                    || (wire.Predicate == null ? wire.PredicateArithmetic != null :
                        wire.PredicateArithmetic is not ("checked-i32" or "wrap-i32")))
                    throw new InvalidDataException("Invalid segment v2 operation contract.");
                return new(wire.Contract, wire.Width, wire.Slice, wire.Reduction,
                    wire.Predicate is { } body ? MapPlan.Read(Encoding.UTF8.GetBytes(body.GetRawText())) : null,
                    wire.PredicateArithmetic == "checked-i32", [.. wire.Stages.Select(s => s.Read())], wire.Take);
            }
            var doc = root.Deserialize<Document>(Options);
            if (doc is not { Schema: Schema, Contract: Contract, Ownership: "borrowed-call",
                Tail: "reject-demanded", Output: "indexed" } ||
                doc.Reduction != (doc.Predicate == null ? "sumBytes" : "countWhere") ||
                doc.Stages.Length > PipelinePlan.MaxStages || doc.Stages.Any(s => s == null))
                throw new InvalidDataException("Invalid segment operation contract.");
            return new(doc.Width,
                doc.Predicate is { } p ? MapPlan.Read(Encoding.UTF8.GetBytes(p.GetRawText())) : null,
                [.. doc.Stages.Select(s => s.Read())], doc.Take);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Malformed segment document.", error);
        }
    }
}
