// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation.Proofs;

public sealed record ProofParameter(string Name, string Type);

public sealed record ProofTerm(string Op, string Type, ImmutableArray<ProofTerm> Args,
    string? Name = null, int? Number = null);

public sealed record ProofStep(string Kind, ImmutableArray<int> References,
    ImmutableArray<ProofTerm> Arguments, string? Lemma = null);

public sealed record ProofTheorem(string Name, ImmutableArray<ProofParameter> Parameters,
    ImmutableArray<ProofTerm> Premises, ProofTerm Conclusion, ImmutableArray<ProofStep> Steps,
    string Rewrite);

/// <summary>Ordered, untrusted theorem declarations. Reading or writing checks
/// representation limits only. It does not establish any conclusion.</summary>
public sealed record ProofModel(ImmutableArray<ProofTheorem> Theorems)
{
    public const string Schema = "give.theorems.v1";
    public const int MaxBytes = 262144;

    private sealed record Wire(string Schema, ImmutableArray<ProofTheorem> Theorems);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 40
    };

    public static ProofModel Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes)
            throw new InvalidDataException($"Expected 1..{MaxBytes} theorem bytes.");
        PlanDocument.CheckEncoding(bytes);
        try
        {
            // Nullable metadata is represented by absence. Null is never
            // legal, including inside a collection of reference types.
            var tokens = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Json.MaxDepth });
            while (tokens.Read())
                if (tokens.TokenType == JsonTokenType.Null)
                    throw new InvalidDataException("Unexpected null in theorem document.");
            var data = JsonSerializer.Deserialize<Wire>(bytes, Json);
            if (data?.Schema != Schema) throw new InvalidDataException($"Expected {Schema}.");
            var model = new ProofModel(data.Theorems);
            model.Validate();
            return model;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Malformed theorem document at {e.Path ?? "$"}.", e);
        }
    }

    public byte[] Write()
    {
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Wire(Schema, Theorems), Json);
        return bytes.Length <= MaxBytes ? bytes :
            throw new InvalidDataException($"Theorem document exceeds {MaxBytes} bytes.");
    }

    private void Validate()
    {
        Limit(Theorems, 32, "theorems");
        int nodes = 0;
        foreach (var theorem in Theorems)
        {
            if (theorem == null || theorem.Rewrite is not ("forward" or "none"))
                throw new InvalidDataException("Expected a theorem with rewrite forward or none.");
            Qualified(theorem.Name);
            Limit(theorem.Parameters, 8, "parameters");
            Limit(theorem.Premises, 16, "premises");
            Limit(theorem.Steps, 16, "steps");
            foreach (var p in theorem.Parameters)
            {
                if (p == null) throw new InvalidDataException("Missing theorem parameter.");
                Identifier(p.Name);
                CheckType(p.Type);
            }
            foreach (var term in theorem.Premises) Term(term, 1);
            Term(theorem.Conclusion, 1);
            foreach (var step in theorem.Steps)
            {
                if (step == null) throw new InvalidDataException("Missing proof step.");
                Identifier(step.Kind);
                if (step.Lemma != null) Qualified(step.Lemma);
                Limit(step.References, 16, "step references");
                Limit(step.Arguments, 8, "step arguments");
                foreach (var term in step.Arguments) Term(term, 1);
            }
        }

        // Count occurrences, including repeated references to a shared subtree.
        void Term(ProofTerm term, int depth)
        {
            if (term == null || depth > 16 || ++nodes > 2048)
                throw new InvalidDataException("Expected terms up to depth 16 and 2048 total term nodes.");
            Qualified(term.Op, allowSingle: true);
            CheckType(term.Type);
            if (term.Name != null) Identifier(term.Name);
            Limit(term.Args, 8, "term arguments");
            foreach (var arg in term.Args) Term(arg, depth + 1);
        }
    }

    private static void Limit<T>(ImmutableArray<T> items, int max, string field)
    {
        if (items.IsDefault || items.Length > max)
            throw new InvalidDataException($"Expected an array of at most {max} {field}.");
    }

    private static void CheckType(string type)
    {
        if (type is not ("int" or "int[]" or "bool"))
            throw new InvalidDataException("Expected theorem type int, int[] or bool.");
    }

    private static void Qualified(string name, bool allowSingle = false)
    {
        if (name is not { Length: > 0 and <= 200 } || !allowSingle && !name.Contains('.'))
            throw new InvalidDataException("Invalid qualified theorem identifier.");
        foreach (string part in name.Split('.')) Identifier(part);
    }

    private static void Identifier(string value)
    {
        if (value is not { Length: > 0 and <= 64 } || value[0] != '_' && !char.IsAsciiLetter(value[0]) ||
            value.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c)))
            throw new InvalidDataException("Expected an ASCII identifier of up to 64 characters.");
    }
}
