// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public sealed partial class SyntaxTree
{
    // Only a clean, standalone Give parse can seed reuse. A packaged, archived
    // or directly constructed tree does not demonstrate how this parser read it.
    private bool CanReuseFunctions { get; init; }
    private FunctionLayout? layout;

    private sealed record FunctionLayout(int HeaderTokens, ImmutableArray<FunctionPart> Functions);

    internal bool SharesFunction(int index, SyntaxTree other)
    {
        var first = Volatile.Read(ref layout);
        var second = Volatile.Read(ref other.layout);
        return first != null && second != null && index < first.Functions.Length && index < second.Functions.Length &&
            ReferenceEquals(first.Functions[index], second.Functions[index]);
    }

    private SyntaxTree? TryUpdateFunctions(SourceText source, List<TextChange> edits, CancellationToken cancellationToken)
    {
        if (!CanReuseFunctions || Unit == null || !Unit.Hooks.IsEmpty || !Root.Types.IsEmpty ||
            !Root.Theorems.IsEmpty || Root.Functions.IsEmpty || Root.UsesTrailingComma ||
            edits.Count > 0 && edits[0].Span.Start < Root.Functions[0].Span.Start) return null;

        var previous = Volatile.Read(ref layout);
        if (previous == null)
        {
            var candidate = CaptureFunctions(cancellationToken);
            if (candidate == null) return null;
            previous = Interlocked.CompareExchange(ref layout, candidate, null) ?? candidate;
        }

        // A part begins just after the previous declaration, including its own
        // leading trivia and visibility. Only edits strictly inside the braces
        // are eligible. Relex the whole affected part so a changed comment,
        // quote or delimiter cannot leak into the next unexamined part.
        int oldStart = Tokens[previous.HeaderTokens - 1].Span.End, newStart = oldStart;
        int change = 0;
        var parts = previous.Functions.ToBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = parts[i];
            int first = change;
            long width = part.Width;
            while (change < edits.Count && edits[change].Span.Start < oldStart + part.Width)
            {
                var edit = edits[change++];
                if (edit.Span.Start < oldStart + part.Body.Start || edit.Span.End > oldStart + part.Body.End)
                    return null;
                width += edit.NewText.Length - edit.Span.Length;
            }
            if (first != change)
            {
                var fragment = source.Text.Substring(newStart, (int)width);
                var parsed = FunctionPart.Parse(fragment, part.Modifier);
                if (parsed == null) return null;
                parts[i] = parsed;
            }
            oldStart += part.Width;
            newStart += (int)width;
        }
        if (change != edits.Count) return null;
        var next = new FunctionLayout(previous.HeaderTokens, parts.MoveToImmutable());
        return PublishFunctions(source, previous, next, cancellationToken);
    }

    private FunctionLayout? CaptureFunctions(CancellationToken cancellationToken)
    {
        int header = GiveUnit.Header(SourceText, new(Tokens, [])).After;
        int index = header;
        var parts = ImmutableArray.CreateBuilder<FunctionPart>(Root.Functions.Length);
        foreach (var function in Root.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int first = index;
            while (index < Tokens.Length && Tokens[index].Span.Start < function.Span.End) index++;
            if (first == index || index == Tokens.Length || Tokens[index - 1].Span.End != function.Span.End)
                return null;
            var part = FunctionPart.Capture(Tokens[first..index], function);
            if (part == null) return null;
            parts.Add(part);
        }
        return index == Tokens.Length - 1 ? new(header, parts.MoveToImmutable()) : null;
    }

    private SyntaxTree? PublishFunctions(SourceText source, FunctionLayout previous, FunctionLayout next,
        CancellationToken cancellationToken)
    {
        var tape = ImmutableArray.CreateBuilder<SyntaxToken>(Tokens.Length);
        var body = ImmutableArray.CreateBuilder<SyntaxToken>(Tokens.Length);
        var functions = ImmutableArray.CreateBuilder<FunctionSyntax>(next.Functions.Length);
        var visible = new HashSet<int>();
        var local = new HashSet<int>();
        tape.AddRange(Tokens.AsSpan(0, next.HeaderTokens));
        int start = tape[^1].Span.End, oldToken = next.HeaderTokens;
        for (int i = 0; i < next.Functions.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = next.Functions[i];
            var prior = previous.Functions[i];
            // Only tokens at the same absolute position can remain the original
            // objects. Bindable nodes are always projected for this snapshot.
            var tokens = ReferenceEquals(part, prior) && start == Tokens[oldToken].FullSpan.Start
                ? Tokens.Slice(oldToken, prior.Tokens.Length) : ShiftTokens(part.Tokens, start);
            oldToken += prior.Tokens.Length;
            var function = ProjectFunction(part.Function, tokens, start, part.ReverseOrder);
            if (function == null) return null;
            tape.AddRange(tokens);
            body.AddRange(tokens.AsSpan((part.Modifier == null ? 0 : 1)..));
            if (part.Modifier == "public") visible.Add(function.Span.Start);
            if (part.Modifier == "internal") local.Add(function.Span.Start);
            functions.Add(function);
            start += part.Width;
        }
        var eof = ShiftToken(Tokens[^1], source.Text.Length - SourceText.Text.Length);
        tape.Add(eof);
        body.Add(eof);
        var root = new CompilationUnitSyntax(functions.MoveToImmutable(), new(0, source.Text.Length));
        try
        {
            var unit = GiveUnit.Complete(source, Unit!.Name, Unit.Imports, Unit.FirstImportSpan, [],
                body.DrainToImmutable(), root, visible, local, GiveTemplates.None);
            return new SyntaxTree(source, new(tape.DrainToImmutable(), []), new(unit.Root, [], []))
            {
                IsGive = true, Unit = unit, CanReuseFunctions = true, layout = next
            };
        }
        catch (GiveSourceError) { return null; }
    }

    // Relative locations and immutable syntax only. Sharing a part cannot keep
    // a prior source, positioned occurrence, semantic view or compilation alive.
    private sealed record FunctionPart(string? Modifier, TextSpan Body, ImmutableArray<SyntaxToken> Tokens,
        FunctionSyntax Function)
    {
        internal int Width => Tokens[^1].Span.End;
        internal ImmutableArray<SyntaxNode> ReverseOrder { get; } = [.. Function.DescendantNodes().Reverse()];

        internal static FunctionPart? Capture(ImmutableArray<SyntaxToken> tokens, FunctionSyntax function)
        {
            if (tokens[^1].Kind != CloseBrace) return null;
            string? modifier = tokens[0].Span.Start == function.Span.Start ? null : tokens[0].Text;
            if (modifier is not (null or "private" or "internal" or "public")) return null;
            int delta = -tokens[0].FullSpan.Start;
            var relative = ShiftTokens(tokens, delta);
            var projected = ProjectFunction(function, relative, delta);
            if (projected == null) return null;
            int open = 0;
            while (open < relative.Length && relative[open].Kind != OpenBrace) open++;
            if (open == relative.Length) return null;
            var inside = TextSpan.FromBounds(relative[open].Span.End, relative[^1].Span.Start);
            return new(modifier, inside, relative, projected);
        }

        internal static FunctionPart? Parse(string text, string? modifier)
        {
            var lex = Lexer.LexGive(text);
            if (!lex.Diagnostics.IsEmpty || lex.Tokens.Length < 2 ||
                lex.Tokens[^2].Kind != CloseBrace || lex.Tokens[^2].Span.End != text.Length) return null;
            var tape = modifier == null ? lex : lex with { Tokens = lex.Tokens[1..] };
            var parsed = Parser.Parse(tape, allowTypesOnly: false, give: true);
            if (!parsed.Diagnostics.IsEmpty || !parsed.MissingTokens.IsEmpty || parsed.Root.UsesTrailingComma ||
                !parsed.Root.Types.IsEmpty || !parsed.Root.Theorems.IsEmpty || parsed.Root.Functions is not [var function] ||
                function.Span.End != text.Length) return null;
            return Capture(lex.Tokens[..^1], function);
        }
    }

    private static ImmutableArray<SyntaxToken> ShiftTokens(ImmutableArray<SyntaxToken> tokens, int delta)
    {
        if (delta == 0) return tokens;
        var result = ImmutableArray.CreateBuilder<SyntaxToken>(tokens.Length);
        foreach (var token in tokens) result.Add(ShiftToken(token, delta));
        return result.MoveToImmutable();
    }

    private static SyntaxToken ShiftToken(SyntaxToken token, int delta)
    {
        if (delta == 0) return token;
        var trivia = token.LeadingTrivia;
        if (!trivia.IsEmpty)
        {
            var moved = ImmutableArray.CreateBuilder<SyntaxTrivia>(trivia.Length);
            foreach (var item in trivia) moved.Add(item with { Span = new(item.Span.Start + delta, item.Span.Length) });
            trivia = moved.MoveToImmutable();
        }
        return token with { Span = new(token.Span.Start + delta, token.Span.Length), LeadingTrivia = trivia };
    }
}
