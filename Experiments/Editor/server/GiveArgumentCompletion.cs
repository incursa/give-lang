// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Imported angle grammar may be unavailable until the package checks.
    // Locate a whole argument on the bounded token tape. Skip balanced calls,
    // indexes and type lists (including a single >> or >>> closing several).
    // The tape locates the cut only. The compiler must verify the new text.
    private int ReceiverDelimiter(int start, int dot)
    {
        int depth = 0, angles = 0;
        for (int i = dot - 1; i > start; i--)
        {
            var token = Tree.Tokens[i];
            if (token.Kind is CloseParen or CloseBracket) { depth++; continue; }
            if (depth > 0)
            {
                if (token.Kind is OpenParen or OpenBracket) depth--;
                continue;
            }
            if (token.Kind is Greater or ShiftRight or UnsignedShiftRight &&
                (angles > 0 || Tree.Tokens[i + 1].Kind == OpenParen))
                angles += token.Text.Length;
            else if (angles > 0)
            {
                if (token.Kind == Less) angles--;
                else if (token.Kind is not (Identifier or Comma)) break;
            }
            else if (token.Kind is Comma or OpenParen) return i;
            else if (token.Kind is not (Identifier or Dot)) break;
        }
        return -1;
    }

    // Capture just the receiver before this statement. Retain the enclosing
    // expression, argument count, siblings and later uses in the same check.
    private IEnumerable<Suggestion> UnfinishedArgument(int start, int dot, TextSpan word,
        IReadOnlyDictionary<string, Document> documents)
    {
        var tokens = Tree.Tokens;
        int delimiter = ReceiverDelimiter(start, dot);
        if (delimiter < 0 || delimiter + 1 == dot || tokens.Any(t => t.Text == CaptureName)) return [];
        int insert = tokens[start].Span.Start;
        if (tokens[start].Kind == Equal)
        {
            if (start == 0 || Tree.FindNode(tokens[start - 1].Span.Start) is not LetSyntax let ||
                let.Name.Span != tokens[start - 1].Span) return [];
            insert = let.Span.Start;
        }
        int first = tokens[delimiter + 1].Span.Start;
        // A local parameter may require a bool or text placeholder. A missing
        // signature gets a single integer probe, never a retry by type.
        var (call, index) = InvocationAt(delimiter);
        var fn = call is { IsMember: false } ? Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == call.Name.Text) : null;
        var type = fn != null && index < fn.ParameterTypes.Length ? fn.ParameterTypes[index].Text : null;
        string source = Source.Text;
        int end = tokens[dot - 1].Span.End;
        string text = source[..insert] + ReceiverCapture + source[first..end] + "; " +
            source[insert..first] + Placeholder(type) + source[word.End..];
        return CheckReceiver(text, insert + ReceiverCapture.Length + end - first, documents);
    }
}
