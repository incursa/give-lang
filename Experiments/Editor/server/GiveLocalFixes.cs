// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Keep grouping, comments, line endings and evaluation order. Only the
    // compiler can identify the int operand that needs an explicit conversion.
    private object? IntegerTextFix(int start, int end)
    {
        if (!IsGive || package != null || IsFrozen || !Tree.Root.Theorems.IsEmpty ||
            !Tree.Diagnostics.IsEmpty || Tree.Tokens.Length > 8192) return null;
        var issue = diagnostics.FirstOrDefault(d => d is { Code: "MS5108", SuggestedConversion: "FormatInt" } &&
            d.Span.Start <= end && start <= d.Span.End);
        if (issue == null || issue.Span.Length == 0 || issue.Span.End > Source.Text.Length) return null;
        var span = issue.Span;
        if (!Tree.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Any(binary =>
                binary.Operator.Kind == TokenKind.Plus && binary.Left.Span == span))
            return null;

        // A local helper must never intercept the suggested conversion.
        if (Tree.Root.DescendantNodes().Any(n => n switch
        {
            FunctionSyntax fn => fn.Name.Text == "FormatInt" || fn.Parameters.Any(p => p.Text == "FormatInt"),
            TypeDeclarationSyntax type => type.Name.Text == "FormatInt",
            LetSyntax local => local.Name.Text == "FormatInt",
            LambdaSyntax fn => fn.Parameters.Any(p => p.Text == "FormatInt"),
            _ => false
        })) return null;
        string replacement = "FormatInt(" + Source.Text[span.Start..span.End] + ")";
        var proposed = Tree.WithChanges([new TextChange(span, replacement)]);
        // A separate, compiler-marked conversion can be fixed independently.
        // Do not offer a repair that merely exposes a different bad operand.
        if (DataCompiler.BindGive(proposed).Diagnostics.Any(d =>
            d.SuggestedConversion != "FormatInt" ||
            d.Span.Start < span.Start + replacement.Length && span.Start < d.Span.End)) return null;
        var document = new { textDocument = new { uri, version }, edits = new[] { new { range = Range(span), newText = replacement } } };
        return new { title = "Format this integer with FormatInt", kind = "quickfix",
            edit = new { documentChanges = new[] { document } } };
    }
}
