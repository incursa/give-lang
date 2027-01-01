// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;

namespace Monad.Editor;

internal sealed partial class Document
{
    private static bool ExtendedOutcome(TypeDeclarationSyntax scalar) =>
        Integral.Extended(scalar.Fields[^1].Type.Text.TrimStart('#'));

    // Only resolve names in checked type positions. An explicit declaration
    // wins, including an imported type or a user-defined function.
    private TypeDeclarationSyntax? CheckedRecordOutcome(string name)
    {
        const string suffix = "Result";
        if (!VerifiedGive || !name.EndsWith(suffix, StringComparison.Ordinal) ||
            Tree.Root.Functions.Any(f => f.Name.Text == name) ||
            OtherSources().Any(s => s.Declaration is FunctionSyntax f && f.Name.Text == name)) return null;
        // Core results are predeclared. Extended scalar results are added
        // after records, so CharResult can mean the outcome of record Char.
        if (DataCompiler.ScalarOutcome(name) is { } scalar && !ExtendedOutcome(scalar)) return null;
        string payload = name[..^suffix.Length];
        TypeDeclarationSyntax? found = null;
        foreach (var type in AllRecords())
        {
            if (type.Name.Text == name) return null;
            if (type.Name.Text != payload) continue;
            if (found != null || type.TypeParameter != null) return null;
            found = type;
        }
        return found == null ? null : DataCompiler.RecordOutcome(found);
    }

    // Result<X<T>> is a display spelling, not a reserved template name.
    // When a user declaration shares that name, only a checked intrinsic
    // Attempt site distinguishes the synthetic result from the user record.
    private static bool GenericOutcomeName(string name) =>
        name.StartsWith("Result<", StringComparison.Ordinal) && name.EndsWith('>') && name.AsSpan(7).Contains('<');

    private TypeDeclarationSyntax? GenericOutcome(string name, bool fromAttempt)
    {
        if (!VerifiedGive || !GenericOutcomeName(name) ||
            !fromAttempt && AllRecords().Any(t => t.Name.Text == "Result") ||
            AppliedRecord(name[7..^1]) is not { } payload ||
            DataCompiler.RecordOutcome(payload) is not { } outcome) return null;
        return outcome with { Name = outcome.Name with { Text = name } };
    }

    private const string PayloadAdvice = "Demanding value after failure raises Contract.";

    private string? OutcomeAnnotation(SyntaxToken token)
    {
        if (!token.Text.EndsWith("Result", StringComparison.Ordinal)) return null;
        bool slot = Tree.FindNode(token.Span.Start) switch
        {
            LetSyntax let => let.DeclaredType?.Span == token.Span,
            FunctionSyntax { TypeParameter: null } fn => fn.ReturnType?.Span == token.Span ||
                fn.ParameterTypes.Any(t => t.Span == token.Span),
            _ => false
        };
        if (!slot || CheckedRecordOutcome(token.Text) is not { } result) return null;
        var fields = result.Fields.Select(f => $"{f.Type.Text} {f.Name.Text}");
        return $"Give · {token.Text} · {string.Join(", ", fields)} · {PayloadAdvice}";
    }

    private Signature? RecoveryHint(InvocationSyntax call)
    {
        if (call.IsMember || !VerifiedGive || call.Name.Text is not ("Attempt" or "Require" or "Recover") ||
            LocalTypeAt(call.Name.Span) is not { } type) return null;
        if (call.Name.Text == "Attempt")
            return (GenericOutcome(type, true) ?? CheckedRecordOutcome(type)) is { } outcome
                ? new("Attempt", [$"{outcome.Fields[^1].Type.Text} value"], type) : null;
        if (AppliedRecord(type) == null && !AllRecords().Any(t => t.Kind == DeclarationKind.Record &&
            t.Name.Text == type && t.TypeParameter == null))
            return null;
        return call.Name.Text == "Require" ? new("Require", ["condition", $"{type} value"], type)
            : new("Recover", [$"{type} attempt", $"{type} fallback"], type);
    }
}
