// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;

namespace Monad.Compiler;

/// <summary>An immutable parse snapshot. All tokens, even skipped input and EOF, own their leading trivia.</summary>
public sealed partial class SyntaxTree
{
    public SourceText SourceText { get; }
    public ImmutableArray<SyntaxToken> Tokens { get; }
    public ImmutableArray<SyntaxToken> MissingTokens { get; }
    public CompilationUnitSyntax Root { get; }
    /// <summary>The root position in this snapshot. Views of the same path compare equal.</summary>
    public SyntaxOccurrence RootOccurrence => new(this, Root, null, 0);
    public ImmutableArray<Diagnostic> Diagnostics { get; }
    internal bool IsGive { get; private init; }
    internal GiveUnit? Unit { get; private init; }

    private SyntaxTree(SourceText sourceText, LexResult lexed, ParseResult parsed)
    {
        SourceText = sourceText;
        Tokens = lexed.Tokens;
        MissingTokens = parsed.MissingTokens;
        Root = parsed.Root;
        Diagnostics = [.. lexed.Diagnostics.Concat(parsed.Diagnostics).OrderBy(d => d.Span.Start)];
    }

    // A recovered or package-specific root can have a complete source header
    // without a reusable standalone binding environment.
    private (string Name, ImmutableArray<string> Imports)? SourceHeader { get; init; }
    /// <summary>The authored namespace, if the document has a complete header.</summary>
    public string? Namespace => Unit?.Name ?? SourceHeader?.Name;
    /// <summary>Imports in source order for this physical file only.</summary>
    public ImmutableArray<string> Imports => Unit?.Imports ?? SourceHeader?.Imports ?? [];
    public bool ImportsConsole => Imports.Contains("Give.Console");
    public bool IsConstructed => Construction != null;
    private GiveSyntax.Document? Construction { get; init; }
    private ImmutableArray<(TextSpan Span, int TriviaStart)> ExpressionSpans { get; init; }

    internal static SyntaxTree Constructed(GiveUnit unit, ImmutableArray<SyntaxToken> tokens,
        GiveSyntax.Document construction, ImmutableArray<(TextSpan Span, int TriviaStart)> expressionSpans) =>
        new(unit.Source, new(tokens, []), new(unit.Root, [], []))
        {
            Unit = unit, IsGive = true, Construction = construction, ExpressionSpans = expressionSpans
        };

    public static SyntaxTree ParseText(string text, string path = "") => ParseText(new SourceText(text, path));

    public static SyntaxTree ParseText(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lexed = Lexer.Lex(source.Text);
        return new SyntaxTree(source, lexed, Parser.Parse(lexed));
    }

    /// <summary>Parse a Give v3 document for editing. Header and visibility
    /// tokens remain in the token stream, with ordinary declaration spans in Root.
    /// A package or a pinned module still supplies its binding environment.</summary>
    public static SyntaxTree ParseGiveText(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ParseGiveText(source, Lexer.LexGive(source.Text));
    }

    // Only GiveModule uses this entry after verifying a historical source pin.
    internal static SyntaxTree ParseArchivedGive(SourceText source) =>
        ParseGiveText(source, GiveModule.LexLegacyLoops(source)).WithArchivedBinding();

    private static SyntaxTree ParseGiveText(SourceText source, LexResult lex)
    {
        if (lex.Tokens[0].Text != "namespace")
            return new SyntaxTree(source, lex, Parser.Parse(lex, allowTypesOnly: false, give: true)) { IsGive = true };
        try
        {
            var unit = GiveUnit.ParseCore(source, lex);
            return new SyntaxTree(source, lex, new(unit.Root, [], []))
            {
                IsGive = true, Unit = unit, CanReuseFunctions = true
            };
        }
        catch (GiveSourceError error)
        {
            var recovery = Parser.Parse(lex, allowTypesOnly: false, give: true);
            return new SyntaxTree(source, lex, recovery with
            {
                Diagnostics = lex.Diagnostics.IsEmpty ? [error.Issue] : []
            }) { IsGive = true, SourceHeader = ReadSourceHeader(source, lex) };
        }
    }

    // Body diagnostics stay on the snapshot. Only errors inside the header
    // prevent navigation from using its namespace and imports.
    private static (string Name, ImmutableArray<string> Imports)? ReadSourceHeader(SourceText source, LexResult lex)
    {
        try
        {
            var header = GiveUnit.Header(source, lex.Diagnostics.IsEmpty ? lex : lex with { Diagnostics = [] });
            int end = lex.Tokens[header.After - 1].Span.End;
            if (lex.Diagnostics.Any(issue => issue.Span.Start < end)) return null;
            return (header.Name, header.Imports);
        }
        catch (GiveSourceError) { return null; }
    }

    internal SyntaxTree WithArchivedBinding()
    {
        var root = Root.WithArchivedCalls() with { LegacyColumns = Root.UsesArrays };
        return new SyntaxTree(SourceText, new(Tokens, []), new(root, MissingTokens, Diagnostics))
        {
            IsGive = IsGive, SourceHeader = SourceHeader, Unit = Unit == null ? null : Unit with { Root = root }
        };
    }

    // Keep the root parsed with imported templates, but never publish the
    // package's binding environment as a standalone unit. Read the physical
    // header because binding can consume imports such as Give.Console.
    internal static SyntaxTree ForPackage(GiveUnit file)
    {
        var lex = Lexer.LexGive(file.Source.Text);
        return new(file.Source, lex, new(file.Root, [], []))
            { IsGive = true, SourceHeader = ReadSourceHeader(file.Source, lex) };
    }

    /// <summary>Apply sorted changes in this snapshot's coordinates. Always publish fresh occurrences.</summary>
    public SyntaxTree WithChanges(IEnumerable<TextChange> changes) => WithChanges(changes, default);

    public SyntaxTree WithChanges(IEnumerable<TextChange> changes, CancellationToken cancellationToken)
    {
        var source = SourceText.WithChanges(changes, out var edits, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var result = IsGive
            ? TryUpdateFunctions(source, edits, cancellationToken) ?? ParseGiveText(source)
            : ParseText(source);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public string ToFullString()
    {
        var output = new StringBuilder(SourceText.Text.Length);
        foreach (var token in Tokens)
        {
            foreach (var trivia in token.LeadingTrivia) output.Append(trivia.Text);
            output.Append(token.Text);
        }
        return output.ToString();
    }

    /// <summary>Return the token owning an offset, including leading trivia. EOF owns the final offset.</summary>
    public SyntaxToken FindToken(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, SourceText.Text.Length);
        int low = 0, high = Tokens.Length - 1;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Tokens[mid].Span.End <= offset) low = mid + 1;
            else high = mid;
        }
        return Tokens[low];
    }
}
