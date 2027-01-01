// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>A reviewed give.effects.v1 upper bound for one public entry. The caller
/// is responsible for the provenance of the review. It grants no host authority.</summary>
public sealed class EntryEffectContract
{
    public static int MaxBytes => Array.MaxLength;
    public string Export { get; }
    private readonly ImmutableArray<string> inputs;
    private readonly string output;
    private readonly IReadOnlyDictionary<string, HostRequirement> allowed;
    private readonly HashSet<string> possible = new(StringComparer.Ordinal);

    private sealed record Contract(string Schema, string Export, string[] Inputs, string Output, Operation[] Operations);
    private sealed record Operation(string Name, string[] Inputs, string Output, string Effect,
        string? Resource, string[]? Groups, bool Possible);

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>Read only the reviewed contract, without package evidence, bindings or scopes.
    /// Property order and whitespace are immaterial. All fields are required.</summary>
    public static EntryEffectContract Read(ReadOnlySpan<byte> reviewed)
    {
        if (reviewed.Length > MaxBytes)
            throw new InvalidDataException("Effect ceiling exceeds host byte storage.");
        try
        {
            if (JsonSerializer.Deserialize<Contract>(reviewed, Strict) is not
                { Schema: "give.effects.v1", Operations: not null } prior)
                throw new InvalidDataException("Expected a give.effects.v1 ceiling with an operation list.");
            return new(prior);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Malformed give.effects.v1 contract at {e.Path ?? "$"}. " +
                "Check for missing, unknown or duplicate fields and invalid values.", e);
        }
    }

    private EntryEffectContract(Contract prior)
    {
        Export = prior.Export;
        output = prior.Output;
        if (!EntryRegistry.Qualified(Export) ||
            !prior.Inputs.All(EntryRegistry.ValueType) || !EntryRegistry.ValueType(output) &&
            !RecordLayout.PublicResult(output, Export))
            throw new InvalidDataException($"Invalid public signature for '{Export}'.");
        inputs = [.. prior.Inputs];

        var requirements = ImmutableArray.CreateBuilder<HostRequirement>(prior.Operations.Length);
        foreach (var op in prior.Operations)
        {
            if (op is null || op.Groups?.Length > 16)
                throw new InvalidDataException("Invalid effect ceiling operation.");
            var mode = op.Effect switch
            {
                "pure" => Effect.Pure, "read" => Effect.Read, "ordered" => Effect.Ordered,
                _ => throw new InvalidDataException("Expected effect pure, read or ordered.")
            };
            requirements.Add(new(op.Name, [.. op.Inputs], op.Output, mode, op.Resource,
                op.Groups == null ? default : [.. op.Groups]));
            if (op.Possible) possible.Add(op.Name);
        }
        allowed = EntryEffects.ValidateCeiling(requirements.MoveToImmutable());
    }

    /// <summary>Require an exact public signature and coverage of every retained
    /// operation, including dormant ones. Possible demand may only narrow.</summary>
    public void Check(EntryEffects inferred)
    {
        ArgumentNullException.ThrowIfNull(inferred);
        if (Export != inferred.Export || !inputs.SequenceEqual(inferred.Inputs) || output != inferred.Output)
            throw new InvalidDataException($"Effect ceiling does not match the public signature of '{inferred.Export}'.");
        inferred.CheckCoverage(allowed);
        foreach (var op in inferred.Operations)
            if (op.Possible && !possible.Contains(op.Requirement.Name))
            {
                var site = op.Sites.First(s => s.Possible);
                throw new InvalidDataException($"Previously dormant '{op.Requirement.Name}' now possible at {site.Body} slot {site.Slot}.");
            }
    }

    /// <summary>Infer again on this package. Link exactly the reviewed public names
    /// together using only the supplied bindings after every review succeeds.</summary>
    public static ImmutableDictionary<string, LinkedEntry> Link(EntryPackage package,
        ImmutableArray<EntryEffectContract> contracts, ImmutableArray<HostBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (contracts.IsDefaultOrEmpty)
            throw new InvalidDataException("Expected reviewed entry contracts.");
        var reviews = new Dictionary<string, EntryEffectContract>(StringComparer.Ordinal);
        foreach (var review in contracts)
            if (review == null || !reviews.TryAdd(review.Export, review))
                throw new InvalidDataException("Expected distinct reviewed entry contracts.");
        ImmutableArray<string> entries = [.. reviews.Keys];
        foreach (var inferred in EntryEffects.InferMany(package, entries))
            reviews[inferred.Export].Check(inferred);
        return package.Link(entries, bindings);
    }
}
