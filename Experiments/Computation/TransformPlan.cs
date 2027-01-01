// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>A pure single-result process boundary. An int is data, never
/// a console exit code. The nested package retains its existing verifier.</summary>
public sealed class TransformPlan
{
    public const string Schema = "give.transform.v1";
    public const string RecordSchema = "give.transform.v2";
    public EntryPackage Package { get; }
    public string Name => Package.Exports[0];
    public string Version { get; }
    public string? RecordInput { get; }
    public string? Input { get; }
    /// <summary>Verified immutable input shape, shared by every invocation.</summary>
    public RecordLayout? InputLayout { get; }

    public TransformPlan(EntryPackage package) : this(package, null, false) { }

    public TransformPlan(EntryPackage package, string? recordInput) : this(package, recordInput, true) { }

    private TransformPlan(EntryPackage package, string? recordInput, bool recordVersion)
    {
        ArgumentNullException.ThrowIfNull(package);
        Package = package;
        Version = recordVersion ? RecordSchema : Schema;
        if (package.Exports.Length != 1 || package.Library != null ||
            package.Analyze(Name) is not { Requirements.IsEmpty: true } root ||
            root.Dependencies.Length + 1 != package.Definitions.Length ||
            (!recordVersion && (package.RecordResults.Count != 0 || root.Inputs.Length > 1)))
            throw new InvalidDataException("Expected one closed, pure transform and its dependencies.");
        if (recordVersion)
        {
            if (recordInput == null)
            {
                if (root.Inputs.Length > 1 || package.RecordResults.Count == 0)
                    throw new InvalidDataException("Expected a record result and at most one scalar input.");
            }
            else
            {
                InputLayout = RecordLayout.Parse(recordInput);
                if (!InputLayout.Leaves.SequenceEqual(root.Inputs))
                    throw new InvalidDataException("Record input leaves differ from the entry signature.");
            }
        }
        RecordInput = recordInput;
        Input = recordInput ?? (root.Inputs.Length == 0 ? null : root.Inputs[0]);
    }

    private sealed record Wire(string Schema, JsonElement Package,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement RecordInput = default);
    private sealed record RecordWire(string Schema, string? RecordInput, JsonElement Package);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public byte[] Write()
    {
        var package = JsonElement.Parse(Package.Write());
        var bytes = Version == Schema
            ? JsonSerializer.SerializeToUtf8Bytes(new Wire(Schema, package), Options)
            : JsonSerializer.SerializeToUtf8Bytes(new RecordWire(RecordSchema, RecordInput, package), Options);
        return bytes.Length <= EntryPackage.MaxBytes ? bytes : throw new InvalidDataException("Transform exceeds the host byte array capacity.");
    }

    public static TransformPlan Read(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (bytes.Length > EntryPackage.MaxBytes)
                throw new InvalidDataException("Expected a transform within the host byte array capacity.");
            PlanDocument.CheckEncoding(bytes);
            // Missing and explicit null have different meanings. Only v2
            // carries recordInput, even when just the result is a record.
            if (JsonSerializer.Deserialize<Wire>(bytes, Options) is not
                { Package.ValueKind: JsonValueKind.Object } wire)
                throw new InvalidDataException("Expected a transform package.");
            bool legacy = wire.Schema == Schema && wire.RecordInput.ValueKind == JsonValueKind.Undefined;
            if (!legacy && (wire.Schema != RecordSchema ||
                wire.RecordInput.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
                throw new InvalidDataException("Unexpected transform version or record input.");
            var package = EntryPackage.Read(System.Text.Encoding.UTF8.GetBytes(wire.Package.GetRawText()));
            if (legacy) return new(package);
            var plan = new TransformPlan(package, wire.RecordInput.Deserialize<string?>(Options));
            if (!bytes.SequenceEqual(plan.Write()))
                throw new InvalidDataException("Noncanonical record transform.");
            return plan;
        }
        catch (JsonException e) { throw new InvalidDataException("Malformed transform.", e); }
    }
}
