// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    // Namespace parsing consults only helper headers from other files.
    // Record templates keep their file-local grammar and layout checks.
    internal static IEnumerable<string> HelperHeaders(LexResult input) =>
        new Reader(Tape(input), true).FindGenericNames(helpersOnly: true);

    private sealed partial class Reader
    {
        // Names from this file and its explicit imports share a reader-local
        // lookup. Only records can introduce a type, both kinds can be called.
        private HashSet<string>? genericNames;
        private HashSet<string>? recordTemplates;

        internal HashSet<string> FindGenericNames(bool helpersOnly = false)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (importedRecords is { Count: > 0 })
            {
                recordTemplates = new(importedRecords, StringComparer.Ordinal);
                names.UnionWith(recordTemplates);
            }
            if (importedHelpers != null) names.UnionWith(importedHelpers);
            int depth = 0;
            for (int i = 0; i + 5 < tokens.Length; i++)
            {
                if (tokens[i].Kind == OpenBrace) depth++;
                else if (tokens[i].Kind == CloseBrace) depth--;
                else if (depth == 0 && tokens[i].Kind == Identifier)
                {
                    int name = i + 1;
                    // Only an actual declaration boundary can start an applied
                    // result. A comparison in a constant cannot declare a helper.
                    bool boundary = i == 0 || tokens[i - 1].Kind is CloseBrace or Semicolon;
                    // A peer's raw tape still has its visibility tokens.
                    // Keep an invalid public/internal helper recognizable
                    // so the declaration reports GV2085 in either file order.
                    if (helpersOnly && !boundary && !(i > 1 &&
                        tokens[i - 1].Text is "private" or "public" or "internal" &&
                        tokens[i - 2].Kind is CloseBrace or Semicolon)) continue;
                    if (boundary || helpersOnly)
                    {
                        if (tokens[name].Kind == Less) name = ScanAngles(name, out _) ?? name;
                        if (tokens[name].Kind == OpenBracket && tokens[name + 1].Kind == CloseBracket) name += 2;
                    }
                    if (name + 4 >= tokens.Length || tokens[name].Kind != Identifier ||
                        tokens[name + 1].Kind != Less || tokens[name + 2].Kind != Identifier) continue;
                    int close = name + 3;
                    if (tokens[close].Kind == Comma && tokens[close + 1].Kind == Identifier) close += 2;
                    if (close + 1 >= tokens.Length || tokens[close].Kind != Greater) continue;
                    if (tokens[close + 1].Kind == OpenParen) names.Add(tokens[name].Text);
                    else if (!helpersOnly && name == i + 1 && tokens[i].Text == "record" && tokens[close + 1].Kind == OpenBrace)
                    {
                        (recordTemplates ??= new(StringComparer.Ordinal)).Add(tokens[name].Text);
                        names.Add(tokens[name].Text);
                    }
                }
            }
            return names;
        }

        private bool AtGenericHeader(int offset)
        {
            if (!give || Peek(offset) != Identifier) return false;
            int name = TypeEnd(offset);
            return Peek(name) == Identifier && TypeSlot(name + 1);
        }

        private bool AtGenericCall() => AtGenericCall(out _);

        private bool AtGenericCall(out (int Tokens, int Closers) interrupted)
        {
            interrupted = default;
            return give && Kind == Identifier && Peek(1) == Less &&
                (inTheorem || (genericNames ??= FindGenericNames()).Contains(Current.Text)) &&
                ScanAngles(PeekIndex(1), out int count, out interrupted) != null && Peek(count + 1) == OpenParen;
        }

        private int? AngleEnd(int offset) =>
            ScanAngles(PeekIndex(offset), out int count) == null ? null : offset + count;

        private int? ScanAngles(int start, out int count) => ScanAngles(start, out count, out _);

        // Scan once on the original tape. Return the raw index after a complete
        // application and the number of tokens Take would consume. Each level
        // accepts one or two named types; a shift closes whole levels only.
        private int? ScanAngles(int start, out int count, out (int Tokens, int Closers) interrupted)
        {
            interrupted = default;
            count = 0;
            if (tokens[start].Kind != Less) return null;
            var second = new List<bool>();
            int position = start;
            bool canOpen = true;
            do
            {
                var kind = Next();
                count++;
                if (canOpen && kind == Less)
                {
                    second.Add(false);
                }
                else if (kind == Comma && !second[^1]) second[^1] = true;
                else
                {
                    int width = kind switch { Greater => 1, ShiftRight => 2, UnsignedShiftRight => 3, _ => 0 };
                    // An identifier after a complete argument might start the
                    // next declaration. Preserve every outstanding close and
                    // let the caller confirm the boundary before recovering.
                    if (kind == Identifier) interrupted = (count - 1, second.Count);
                    if (width == 0 || width > second.Count) return null;
                    second.RemoveRange(second.Count - width, width);
                    canOpen = false;
                    continue;
                }
                if (Next() != Identifier) return null;
                count++;
                canOpen = true;
            } while (second.Count != 0);
            return position;

            TokenKind Next()
            {
                while (tokens[position].Kind == Bad) position++;
                return tokens[position++].Kind;
            }
        }

        // A single empty suffix belongs to the complete type. Keep it out of
        // ScanAngles so F<N[]>() cannot become a type application.
        private bool ArraySuffix(int offset) => Peek(offset) == OpenBracket && Peek(offset + 1) == CloseBracket;

        private bool AtArrayType(int offset = 0) =>
            give && Peek(offset) == Identifier && ArraySuffix(offset + 1);

        private bool AtArrayCall()
        {
            if (!give || Kind != Identifier) return false;
            if (Peek(1) != Less) return ArraySuffix(1) && Peek(3) == OpenParen;
            int end = TypeEnd(0);
            return end > 3 && Peek(end - 1) == CloseBracket && Peek(end) == OpenParen;
        }

        // Operation signatures and lambda parameters previously
        // accepted only simple names, never applied generic products.
        private SyntaxToken TakeSimpleType() => AtArrayType() ? TakeType() : Take();

        private int TypeEnd(int offset)
        {
            int next = offset + 1;
            if (AtArrayType(offset)) return next + 2;
            if (!give || Peek(next) != Less) return next;
            genericNames ??= FindGenericNames();
            if (recordTemplates?.Contains(PeekToken(offset).Text) != true || AngleEnd(next) is not int end)
                return next;
            return ArraySuffix(end) ? end + 2 : end;
        }

        private SyntaxToken TakeType()
        {
            int count = TypeEnd(0);
            var type = Take();
            if (count == 1) return type;
            var name = new System.Text.StringBuilder(type.Text);
            while (--count > 0) name.Append(Take().Text);
            return type with { Text = name.ToString(), Span = SpanFrom(type.Span.Start) };
        }

        private SyntaxToken TakeTypeArgument()
        {
            int count = AngleEnd(0)!.Value;
            Take();
            var first = Take();
            if (count == 3) { Take(); return first; }
            var name = new System.Text.StringBuilder(first.Text);
            int last = end;
            while (count-- > 2)
            {
                var token = Take();
                name.Append(token.Text);
                if (count > 2) last = end;
                else if (token.Text.Length > 1) last = end - 1;
            }
            return first with { Text = name.ToString(0, name.Length - 1),
                Span = TextSpan.FromBounds(first.Span.Start, last) };
        }

        private bool TypeSlot(int offset) => Peek(offset) == Less && Peek(offset + 1) == Identifier &&
            (Peek(offset + 2) == Greater && Peek(offset + 3) == OpenParen ||
             Peek(offset + 2) == Comma && Peek(offset + 3) == Identifier &&
             Peek(offset + 4) == Greater && Peek(offset + 5) == OpenParen);

        private SyntaxToken ParseTypeSlot()
        {
            Take(); // '<'
            var first = Expect(Identifier, "a type parameter");
            if (Kind == Comma)
            {
                Take();
                var second = Expect(Identifier, "a second type parameter");
                first = first with { Text = first.Text + "," + second.Text, Span = SpanFrom(first.Span.Start) };
            }
            Expect(Greater, "'>' after the type parameter list");
            return first;
        }
    }
}
