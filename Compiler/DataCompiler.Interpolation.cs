// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    /// <summary>Map a decoded UTF-16 span in a literal or template fragment back
    /// to the source token. A zero-length span locates an insertion before the
    /// next decoded unit. An incomplete or invalid token has no mapping.</summary>
    public static TextSpan? TextSourceSpan(SyntaxToken token, TextSpan decoded)
    {
        if (DecodeTextLiteral(token) is not { } value || decoded.End > value.Length) return null;
        bool quoted = token.Kind == TokenKind.QuotedText;
        bool raw = token.Fragment?.Raw == true;
        bool line = token.Fragment?.StartsLine == true;
        int margin = token.Fragment?.Margin ?? 0;
        string source = token.Text;
        int end = source.Length - (quoted ? 1 : 0);
        int i = quoted ? 1 : 0, start = 0;
        // Walk only on request. Keep no position array proportional to the size
        // of every literal in a module. Escapes always produce one UTF-16 unit
        // (a supplementary scalar can have two consecutive Unicode escapes).
        for (int unit = 0; ; unit++)
        {
            if (unit == decoded.End && decoded.Length != 0)
                return TextSpan.FromBounds(token.Span.Start + start, token.Span.Start + i);
            if (raw && line)
                for (int n = 0; n < margin && i < end && source[i] is ' ' or '\t'; n++) i++;
            if (unit == decoded.Start)
            {
                if (decoded.Length == 0) return new(token.Span.Start + i, 0);
                start = i;
            }
            if (i >= end) return null;
            char c = source[i++];
            if (!raw && c == '\\') i += source[i] == 'u' ? 5 : 1;
            else if (!raw && !quoted && c is '{' or '}') i++;
            line = c is '\r' or '\n';
        }
    }

    private sealed partial class Analysis
    {
        private async Traversal<Value> BindTemplate(TemplateSyntax template, Context scope,
            Func<ExpressionSyntax, Context, Traversal<Value>> bind, EmitValue emit)
        {
            if (!unified || textMode != GiveTextMode.Inline)
            {
                Error("GV2028", template.Start.Span,
                    "Raw and interpolated strings require Give v3 with inline text. Remove --legacy-text.");
                return default;
            }

            // A source bundle containing even an empty or uncalled template
            // needs a reader which understands its spelling. The actual plan
            // still selects its version from the instructions emitted.
            UsesInlineText = true;
            Value? result = null;
            foreach (var part in template.Parts)
            {
                var next = part is InterpolationSyntax hole
                    ? Format(await bind(hole.Value, scope), hole)
                    : await bind(part, scope);
                // Keep the same order and failure behavior as a chain of +.
                result = result is { } left
                    ? emit("Concat", TextKind.Text, [left.Slot, next.Slot],
                        TextSpan.FromBounds(template.Span.Start, part.Span.End), scope)
                    : next;
            }
            return result ?? emit("Text", TextKind.Text, [], template.Span, scope, text: "");

            Value Format(Value value, InterpolationSyntax hole)
            {
                RecordHole(hole, value.Kind);
                return FormatScalar(value, hole.Value.Span, scope, emit, console: false);
            }
        }

        private Value FormatScalar(Value value, TextSpan span, Context scope, EmitValue emit, bool console)
        {
            switch (value.Kind)
            {
                case TextKind.Text: return value;
                case TextKind.Int: return emit("FormatInt", TextKind.Text, [value.Slot], span, scope);
                case TextKind.Long: return emit("FormatLong", TextKind.Text, [value.Slot], span, scope);
                case { } type when Extended(type):
                    return emit("FormatPrimitive", TextKind.Text, [value.Slot], span, scope);
                case TextKind.Bool:
                    int bit = emit("Flag", TextKind.Int, [value.Slot], span, scope).Slot;
                    int yes = emit("Text", TextKind.Text, [], span, scope.Under(bit + 1), text: "true").Slot;
                    int no = emit("Text", TextKind.Text, [], span, scope.Under(-bit - 1), text: "false").Slot;
                    return emit("Select", TextKind.Text, [bit, yes, no], span, scope);
                case null when value.Product == null: return default;
                default:
                    Error("GV2029", span, console
                        ? "Console output requires text, an integer, bit, char or bool."
                        : $"Cannot interpolate {value.Product ?? Name(value.Kind!.Value)}. Supply a string, int, long or bool.");
                    return default;
            }
        }
    }
}
