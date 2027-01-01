// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

namespace Monad.EmbeddedLanguages;

/// <summary>One decoded fragment or an opaque, typed hole. No executable tree or value.</summary>
public readonly record struct Fragment(string? Text, string? HoleType);

/// <summary>UTF-16 in one decoded fragment, or (0, 0) for a whole interpolation site.</summary>
public sealed record Issue(string Code, string Message, int Part, int Offset, int Length, bool Delete = false);

/// <summary>Trusted local code supplied by the editor. An identifier cannot load code.</summary>
public interface IEmbeddedLanguage
{
    string Id { get; }
    Issue? Inspect(ImmutableArray<Fragment> parts);
}

public sealed record Notice(string Language, string Code, string Message, TextSpan Span, bool Delete);

public sealed class LanguageServices(IEnumerable<IEmbeddedLanguage> services)
{
    private readonly ImmutableDictionary<string, IEmbeddedLanguage> local =
        services.ToImmutableDictionary(s => s.Id, StringComparer.Ordinal);

    public ImmutableArray<Notice> Inspect(SyntaxTree tree, GiveBinding binding) =>
        binding.Diagnostics.IsEmpty ? Inspect(tree, binding.TextArguments) : [];

    public ImmutableArray<Notice> Inspect(SyntaxTree tree, ImmutableDictionary<TextSpan, GiveTextArgument> arguments) =>
        arguments.IsEmpty ? [] : Inspect(tree, null, span => arguments.GetValueOrDefault(span));

    public ImmutableArray<Notice> Inspect(SyntaxTree tree, GivePackage package) =>
        Inspect(tree, package, span => package.TextArgumentAt(tree.SourceText.Path, span));

    private ImmutableArray<Notice> Inspect(SyntaxTree tree, GivePackage? package, Func<TextSpan, GiveTextArgument?> lookup)
    {
        if (local.Count == 0 || !tree.Diagnostics.IsEmpty) return [];
        // Binding rejects import conflicts. Match a member by owner and name,
        // then use its formal position, independent of argument spelling.
        Dictionary<(string, int), IEmbeddedLanguage?> hints = [];
        void Declare(SourceText source, FunctionSyntax fn, string owner = "")
        {
            int line = source.GetLinePosition(fn.Span.Start).Line;
            int start = source.GetOffset(line, 0);
            // A top-level access modifier is separated by the Give unit reader.
            var prefix = source.Text[start..fn.Span.Start].Trim();
            if (prefix is not ("" or "public" or "internal" or "private" or "static" or
                "public static" or "internal static" or "private static")) return;
            while (line > 0)
            {
                int previous = source.GetOffset(--line, 0);
                var text = source.Text[previous..start].Trim();
                start = previous;
                if (!text.StartsWith("//", StringComparison.Ordinal)) break;
                if (text[2..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    is not ["give.syntax", var parameter, var language]) continue;
                for (int i = 0; i < fn.Parameters.Length; i++)
                    if (fn.Parameters[i].Text == parameter)
                    {
                        var key = (owner + fn.Name.Text, i);
                        // Conflicting metadata should never activate a service.
                        if (!hints.TryAdd(key, local.GetValueOrDefault(language))) hints[key] = null;
                    }
            }
        }
        void Read(SourceText source, SyntaxNode declaration)
        {
            if (declaration is FunctionSyntax fn) Declare(source, fn);
            if (declaration is TypeDeclarationSyntax type)
                foreach (var member in type.Members) Declare(source, member, type.Name.Text + ".");
        }
        foreach (var fn in tree.Root.Functions) Read(tree.SourceText, fn);
        foreach (var type in tree.Root.Types) Read(tree.SourceText, type);
        if (package != null)
            foreach (var (file, declaration) in package.VisibleFrom(tree.SourceText.Path)) Read(file, declaration);

        if (hints.Count == 0) return [];
        var result = ImmutableArray.CreateBuilder<Notice>();
        foreach (var value in tree.Root.DescendantNodes())
            if (value is TextLiteralSyntax or TemplateSyntax && lookup(value.Span) is { } target &&
                hints.GetValueOrDefault((target.Function, target.ParameterIndex)) is { } service &&
                Check(value, target.HoleTypes, service) is { } notice)
                result.Add(notice);
        return result.DrainToImmutable();
    }

    private static Notice? Check(SyntaxNode value, ImmutableArray<string> types, IEmbeddedLanguage service)
    {
        ImmutableArray<ExpressionSyntax> parts = value is TemplateSyntax t ? t.Parts : [(TextLiteralSyntax)value];
        var fragments = ImmutableArray.CreateBuilder<Fragment>();
        int index = 0;
        foreach (var part in parts)
        {
            if (part is TextLiteralSyntax literal && DataCompiler.DecodeTextLiteral(literal.Token) is { } text)
                fragments.Add(new(text, null));
            else if (part is InterpolationSyntax && index < types.Length)
                fragments.Add(new(null, types[index++]));
            else return null;
        }
        if (index != types.Length) return null;
        // Supply a final insertion point even when a template ends in
        // a hole. Missing punctuation belongs after the expression.
        if (parts.IsEmpty || parts[^1] is InterpolationSyntax) fragments.Add(new("", null));
        var decoded = fragments.DrainToImmutable();
        Issue? issue;
        try { issue = service.Inspect(decoded); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        if (issue == null || (uint)issue.Part >= (uint)decoded.Length ||
            issue.Offset < 0 || issue.Length < 0 ||
            string.IsNullOrWhiteSpace(issue.Code) || string.IsNullOrWhiteSpace(issue.Message)) return null;
        TextSpan span;
        if (issue.Part == parts.Length)
        {
            if (issue.Offset != 0 || issue.Length != 0) return null;
            span = new(((TemplateSyntax)value).End.Span.Start, 0);
        }
        else if (parts[issue.Part] is TextLiteralSyntax literal)
        {
            var text = decoded[issue.Part].Text!;
            bool Boundary(int i) => i == text.Length || !char.IsLowSurrogate(text[i]);
            if (issue.Offset > text.Length - issue.Length || !Boundary(issue.Offset) ||
                !Boundary(issue.Offset + issue.Length) ||
                DataCompiler.TextSourceSpan(literal.Token, new(issue.Offset, issue.Length)) is not { } mapped)
                return null;
            span = mapped;
        }
        else
        {
            if (issue.Offset != 0 || issue.Length != 0 || issue.Delete) return null;
            span = parts[issue.Part].Span;
        }
        return new(service.Id, issue.Code, issue.Message, span, issue.Delete && span.Length != 0);
    }
}
