// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private ImmutableDictionary<TextSpan, GiveConstantInfo> constants = ImmutableDictionary<TextSpan, GiveConstantInfo>.Empty;

    // Call only after lexical resolution or a visibility-filtered import lookup.
    // Same offsets can identify unrelated names in different files or snapshots.
    private GiveConstantInfo? ConstantFact(string path, TextSpan declaration) =>
        package == null ? constants.GetValueOrDefault(declaration) : package.ConstantAt(path, declaration);

    // The first field of a.b.c can be parsed as a port on a reference.
    // The lexical model deliberately does not infer a constant in that form.
    // Only an unambiguous checked record in the current scope can fill the gap.
    private (SourceText Source, FunctionSyntax Declaration)? RecordConstant(string name) =>
        VisibleConstant(name, recordOnly: true);

    private (SourceText Source, FunctionSyntax Declaration)? VisibleConstant(string name, bool recordOnly)
    {
        (SourceText, FunctionSyntax)? result = null;
        var local = Tree.Root.Functions.Select(f => (Source, (SyntaxNode)f));
        foreach (var (source, declaration) in local.Concat(OtherSources()))
        {
            if (declaration is not FunctionSyntax { ConstantKeyword: not null } fn || fn.Name.Text != name ||
                recordOnly && ConstantFact(source.Path, fn.Name.Span)?.FieldCount == null) continue;
            if (result != null) return null;
            result = (source, fn);
        }
        return result;
    }

    private string? ConstantSummary(string path, TextSpan declaration)
    {
        if (path == uri && frozenSizes.TryGetValue(declaration, out var sizeLabel)) return sizeLabel;
        var fact = ConstantFact(path, declaration);
        // Include the per-line length prefixes. Never expose the contents
        // or recover a count by interpreting the initializer in the editor.
        if (fact?.Kind == TextKind.Lines)
            return fact.ItemCount is int count && fact.ByteLength is int size
                ? FormattableString.Invariant($"{count} line{(count == 1 ? "" : "s")} · {size} encoded bytes")
                : null;
        if (fact?.ItemCount is int items)
            return VerifiedGive ? FormattableString.Invariant($"{items} element{(items == 1 ? "" : "s")}") : null;
        if (fact?.FieldCount is int fields)
            return FormattableString.Invariant($"{fields} checked field{(fields == 1 ? "" : "s")}");
        if (fact?.ByteLength is int bytes)
        {
            string unit = fact.Kind == TextKind.Text ? "UTF-8 byte" : "byte";
            return FormattableString.Invariant($"{bytes} {unit}{(bytes == 1 ? "" : "s")}");
        }
        if (fact?.Number is not { } value) return null;
        return fact.Kind switch
        {
            TextKind.Bool => value == 0 ? "false" : "true",
            TextKind.Char => FormattableString.Invariant($"U+{value:X4}"),
            _ => value.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static string ConstantLabel(FunctionSyntax declaration)
    {
        // A recovered buffer may contain an arbitrarily long identifier.
        // Bound display only. Definition spans and replacement text stay exact.
        static string Short(string name) => name.Length <= 96 ? name : name[..95] + "…";
        return $"const {Short(declaration.ReturnType?.Text ?? "?")} {Short(declaration.Name.Text)}";
    }

    private string ConstantDescription(string path, FunctionSyntax declaration)
    {
        string signature = ConstantLabel(declaration);
        return ConstantSummary(path, declaration.Name.Span) is { } summary
            ? $"Give · {summary} · {signature}" : "Give · " + signature;
    }
}
