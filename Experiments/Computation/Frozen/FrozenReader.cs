// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Monad.Computation.Frozen;

/// <summary>One checked scalar body and all its external bytes bindings. Pin must
/// be approved independently. Creation itself authorizes no invocation.</summary>
public sealed class FrozenReader
{
    private readonly byte[] scalar;
    private readonly string tablePin;
    private readonly string[] inputs;
    private readonly FrozenReference[] references;

    public string Pin { get; }
    // Do not expose the plan used for execution or the backing arrays of
    // verified metadata, even through immutable collection interop.
    public ScalarPlan Plan => ScalarPlan.Read(scalar);
    /// <summary>Non-bytes leaf types in depth-first declaration order.</summary>
    public ImmutableArray<string> Inputs => [.. inputs];
    /// <summary>One expected typed reference per bytes leaf, including unused leaves.</summary>
    public ImmutableArray<FrozenReference> References => [.. references];

    public static FrozenReader Create(ScalarPlan plan, FrozenIndex index)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(index);
        return new(Encoding.UTF8.GetBytes(plan.Write()), index);
    }

    private FrozenReader(byte[] scalar, FrozenIndex index)
    {
        this.scalar = scalar;
        var plan = ScalarPlan.Read(scalar);
        ImmutableArray<string> leaves = plan.Input == "bytes" ? ["bytes"] :
            plan.InputLayout?.Leaves ?? throw new InvalidDataException("Expected bytes or one record input.");
        if (!leaves.Contains("bytes") || index.BindingCount != leaves.Count(t => t == "bytes"))
            throw new InvalidDataException("Expected one raw binding per bytes leaf and at least one bytes leaf.");
        inputs = [.. leaves.Where(t => t != "bytes")];
        if (inputs.Any(t => t is not ("int" or "long" or "bool") && !Integral.Extended(t)))
            throw new InvalidDataException("Expected numeric, bit, char or Boolean dynamic arguments.");
        references = new FrozenReference[index.BindingCount];
        for (int i = 0; i < references.Length; i++)
        {
            var reference = index.ReferenceAt(i);
            if (reference.TypeId != FrozenReference.RawBytesTypeId)
                throw new InvalidDataException($"Expected raw bytes at frozen binding {i}.");
            references[i] = reference;
        }
        CheckUses(plan);
        tablePin = index.Pin;
        Pin = Commit();
    }

    // ScalarPlan checks the operation signatures. Track which slots can carry
    // a frozen value through ANY branch, including dormant slots. Owned values
    // after Retain follow ordinary scalar rules and may be published.
    private static void CheckUses(ScalarPlan plan)
    {
        // Join all callers before checking a shared step once. Only the root
        // can call steps. No frozen seed or next state crosses a back edge.
        var captures = plan.Functions.ToDictionary(pair => pair.Key,
            pair => new bool[pair.Value.Steps.Length + 1], StringComparer.Ordinal);
        CheckBody(plan.Body, new bool[plan.Body.Steps.Length + 1], captures);
        foreach (var (name, body) in plan.Functions)
            CheckBody(body, captures[name], null);
    }

    private static void CheckBody(Plan body, bool[] frozen, Dictionary<string, bool[]>? calls)
    {
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            if (a.Effect != Effect.Pure)
                throw new InvalidDataException($"Unexpected effect at frozen reader slot {a.Id}.");
            // Lazy products may keep an invocation alive for every visit.
            if (a.Name == "BlockState" || ScalarPlan.FoldName(a.Name) != null)
                throw new InvalidDataException("Frozen readers do not support lazy loop state or folds.");
            if (Iteration.StepName(a.Name) is { } target)
            {
                if (calls == null || !a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal))
                    throw new InvalidDataException("Frozen readers support only root byte iteration.");
                if (frozen[a.Inputs[1]])
                    throw new InvalidDataException("A frozen reference cannot seed a loop.");
                // The cursor consumes input 0. The step sees state and one
                // octet, then captures at the same zero-based input positions.
                var parameters = calls[target];
                for (int i = 2; i < a.Inputs.Length; i++)
                    parameters[i + 1] |= frozen[a.Inputs[i]];
                continue;
            }
            if (calls != null && a.Type == "bytes" && (a.Form == Form.Argument ||
                a.Inputs is [1] && a.Name.StartsWith("Field.", StringComparison.Ordinal)))
                frozen[a.Id] = true;
            for (int i = 0; i < a.Inputs.Length; i++)
            {
                if (!frozen[a.Inputs[i]]) continue;
                switch (a.Name)
                {
                    case "ByteAt" or "ByteCount" or "Retain" or "FailureCode" when i == 0:
                        break;
                    case "Slice" or "Copy" or "ValueOrDefault" when i == 0:
                    case "Select" when i > 0:
                    case "Require" or "OptionalValue" when i == 1:
                    case "Recover":
                        frozen[a.Id] = true;
                        break;
                    default:
                        throw new InvalidDataException($"Unsupported frozen input to {a.Name} at slot {a.Id}.");
                }
            }
        }
        if (frozen[body.Result])
            throw new InvalidDataException("A frozen reference cannot escape. Retain a bounded slice first.");
    }

    // SHA-256 over length-prefixed version, canonical scalar UTF-8, raw table
    // digest, then the count and each length-prefixed raw ID and type digest.
    // Counts and lengths are unsigned little-endian 32-bit integers.
    private string Commit()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Number(int n)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)n);
            hash.AppendData(bytes);
        }
        void Field(ReadOnlySpan<byte> value)
        {
            Number(value.Length);
            hash.AppendData(value);
        }
        Field("give.frozen.reader.v1"u8);
        Field(scalar);
        Field(Convert.FromHexString(tablePin));
        Number(references.Length);
        foreach (var item in references)
        {
            Field(Convert.FromHexString(item.Id));
            Field(Convert.FromHexString(item.TypeId));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public void Validate(FrozenTable table, string approvedPin)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (approvedPin != Pin) throw new InvalidDataException("Unapproved frozen reader.");
        if (table.Index.Pin != tablePin) throw new InvalidDataException("Stale frozen table.");
        table.Index.ValidateBindings(references);
    }
}
