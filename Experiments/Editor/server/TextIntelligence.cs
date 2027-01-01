// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // In a host read the first operand is literal, including when a parameter
    // has the same spelling. Do not attach a lexical definition to either token.
    private Dictionary<int, ReferenceSyntax>? readArguments;
    private Dictionary<int, ReferenceSyntax> ReadArguments => readArguments ??= IndexReadArguments();

    private Dictionary<int, ReferenceSyntax> IndexReadArguments()
    {
        var index = new Dictionary<int, ReferenceSyntax>();
        foreach (var call in Tree.Root.DescendantNodes().OfType<InvocationSyntax>())
        {
            if (call is not { IsCall: false, Name.Text: "ReadText", Arguments: [ReferenceSyntax input, ..] }) continue;
            if (!input.Name.IsMissing) index[input.Name.Span.Start] = input;
            if (input.Port is { IsMissing: false } port) index[port.Span.Start] = input;
        }
        return index;
    }

    private ReferenceSyntax? ReadArgument(SyntaxToken token) =>
        IsDataProfile && token.Kind == Identifier ? ReadArguments.GetValueOrDefault(token.Span.Start) : null;

    private static readonly Signature ReadText = new("ReadText", ["input.name"], "text");

    private static string Spelling(TextKind kind) => kind.ToString().ToLowerInvariant();

    private static Signature SignatureFor(TextOp op) => new(op.Name,
        op.Right is { } right
            ? [$"{Spelling(op.Left)} left", $"{Spelling(right)} right"]
            : [$"{Spelling(op.Left)} value"],
        Spelling(op.Result));

    private FunctionSyntax? TextHelper(InvocationSyntax call) =>
        SymbolAt(call.Name.Span.Start) is { Kind: SymbolKind.Function } symbol
            ? Tree.FindNode(symbol.Definition.Start) as FunctionSyntax : null;

    // Auto mode still suggests mixed operations while the user is typing.
    private TextOp? Operation(string name) =>
        Selection == "text" ? TextCatalog.Find(name) : DataCatalog.Find(name);

    private Signature? TextSignature(InvocationSyntax call)
    {
        if (call.IsCall) return null;
        if (TextHelper(call) is { } helper) return SignatureFor(helper);
        if (Selection != "text" && call.Name.Text == "ReadText") return ReadText;
        return Operation(call.Name.Text) is { } op ? SignatureFor(op) : null;
    }

    private string? TextArgumentType(InvocationSyntax call, int index)
    {
        if (TextHelper(call) is { } helper)
            return index < helper.ParameterTypes.Length ? helper.ParameterTypes[index].Text : null;
        if (Operation(call.Name.Text) is { } op)
            return index switch
            {
                0 => Spelling(op.Left),
                1 when op.Right is { } right => Spelling(right),
                _ => null
            };
        return null;
    }

    // Kind hints are local to this snapshot. Follow aliases in declaration order,
    // without expanding helpers or requiring a complete executable plan.
    private Dictionary<TextSpan, string>? textKinds;

    private string? TextType(SymbolInfo symbol)
    {
        textKinds ??= IndexTextKinds();
        return textKinds.GetValueOrDefault(symbol.Definition);
    }

    private Dictionary<TextSpan, string> IndexTextKinds()
    {
        var kinds = new Dictionary<TextSpan, string>();
        foreach (var fn in Tree.Root.Functions)
        {
            for (int i = 0; i < fn.Parameters.Length && i < fn.ParameterTypes.Length; i++)
                if (!fn.Parameters[i].IsMissing)
                    kinds[fn.Parameters[i].Span] = fn.ParameterTypes[i].Text;
            foreach (var local in fn.DescendantNodes().OfType<LetSyntax>())
            {
                if (local.Name.IsMissing) continue;
                var expression = local.Expression;
                while (expression is ParenthesizedExpressionSyntax group) expression = group.Expression;
                string? type = expression switch
                {
                    InvocationSyntax { IsCall: false } call => TextHelper(call)?.ReturnType?.Text ??
                        (Selection != "text" && call.Name.Text == "ReadText" ? "text" :
                            Operation(call.Name.Text) is { } op ? Spelling(op.Result) : null),
                    IntegerSyntax { Number.IsMissing: false } or BinaryExpressionSyntax => "int",
                    ReferenceExpressionSyntax { Reference.Port: null } alias
                        when SymbolAt(alias.Reference.Name.Span.Start) is { } source =>
                        kinds.GetValueOrDefault(source.Definition),
                    _ => null
                };
                if (type is "text" or "bytes" or "lines" or "int") kinds[local.Name.Span] = type;
            }
        }
        return kinds;
    }

    private string? TextDescription(SyntaxToken token, SymbolInfo? symbol)
    {
        if (IsDataProfile && token.Kind == Serial)
            return "serial · Each immediate step requires earlier siblings to succeed. The function waits for its steps before returning.";
        if (token.Kind != Identifier) return null;
        if (ReadArgument(token) is { Name.Text: "input", Port: { IsMissing: false } member })
            return $"Host text input · input.{member.Text}\nReadText asks the host for '{member.Text}'. The host may cancel the read when demand ends.";
        if (symbol is { Kind: SymbolKind.Function } && Tree.FindNode(symbol.Definition.Start) is FunctionSyntax fn)
            return $"Function {symbol.Name}\n{SignatureFor(fn).Label}\n" +
                (IsDataProfile ? "Mixed data program" : "Text profile");
        if (symbol is { Kind: SymbolKind.Local or SymbolKind.Parameter })
            return TextType(symbol) is { } kind ? $"{symbol.Kind} {symbol.Name}\n{kind} {symbol.Name}" :
                $"{symbol.Kind} {symbol.Name}";
        var node = Tree.FindNode(token.Span.Start);
        if (node is InvocationSyntax { IsCall: false } call && call.Name.Span == token.Span &&
            TextSignature(call) is { } signature)
            return $"Text operation · {signature.Label}" + (token.Text switch
            {
                "Length" => "\nCounts UTF-16 code units.",
                "ByteCount" => "\nCounts bytes.",
                "Count" => "\nCounts lines, including empty lines.",
                "ParseInt" => "\nAccepts canonical signed 32-bit decimal without a plus sign, leading zeros or negative zero.",
                "FormatInt" => "\nFormats a signed 32-bit integer as decimal text.",
                "ReadText" => "\nReads text from a named host input.",
                _ => ""
            });
        if (node is FunctionSyntax declaration && (declaration.ReturnType?.Span == token.Span ||
            declaration.ParameterTypes.Any(t => t.Span == token.Span)))
            return token.Text switch
            {
                "int" => "int · Signed 32-bit integer",
                "text" => "text · Well-formed Unicode text",
                "bytes" => "bytes · A sequence of bytes",
                "lines" => "lines · An ordered sequence of text lines",
                _ => null
            };
        return null;
    }

    private IEnumerable<Suggestion> TextSuggestions(FunctionSyntax? fn, int previous, int offset)
    {
        var last = previous < 0 ? EndOfFile : Tree.Tokens[previous].Kind;
        bool parameter = last is OpenParen or Comma && Tree.FindNode(Tree.Tokens[previous].Span.Start) is FunctionSyntax;
        if (fn is null || previous < 0 || Tree.Tokens[previous].Span.Start < fn.Span.Start || parameter)
        {
            foreach (var kind in LibraryTypes.Supported)
            {
                if (parameter && fn?.Name.Text == "main" && kind != TextKind.Text) continue;
                if (kind == TextKind.Int && !IsDataProfile && (!parameter || Selection == "text")) continue;
                yield return new(Spelling(kind), ItemKind.Class, "Value type");
            }
            if (IsDataProfile && !parameter && last != Serial)
                yield return new("serial", ItemKind.Keyword, "Require prior sibling success");
            yield break;
        }
        var context = Tree.FindNode(Tree.Tokens[previous].Span.Start);
        if (last is OpenBrace or Semicolon || last == CloseBrace && context is RegionSyntax)
        {
            if (IsDataProfile)
            {
                yield return new("serial", ItemKind.Keyword, "Require prior sibling success");
                yield return new("par", ItemKind.Keyword, "Allow independent work to overlap");
                if (context is not RegionSyntax)
                    yield return new("if", ItemKind.Keyword, "Return one of two alternatives");
            }
            yield return new("var", ItemKind.Keyword, "Bind a value");
            yield return new("return", ItemKind.Keyword, "Return a named value");
            yield break;
        }
        if (last == Dot && previous > 0 && ReadArgument(Tree.Tokens[previous - 1]) is { Name.Text: "input" })
        {
            // The provider accepts arbitrary simple names. Reuse names from this
            // snapshot and label the example explicitly, without reading a manifest.
            foreach (var input in ReadArguments.Values)
                if (input is { Name.Text: "input", Port: { IsMissing: false } port })
                    yield return new(port.Text, ItemKind.Field, "Host text input used in this document");
            yield return new("rate", ItemKind.Field, "Example host text input");
            yield break;
        }

        bool initializer = last == Equal && context is LetSyntax;
        bool canInvoke = initializer || last == Return && context is ReturnArmSyntax;
        string? expected;
        if (initializer) expected = null;
        else if (last == Return) expected = fn.ReturnType?.Text;
        else if (last is OpenParen or Comma && InvocationAt(previous) is ({ IsCall: false } call, var index))
        {
            if (Selection != "text" && call.Name.Text == "ReadText" && TextHelper(call) == null)
            {
                if (index == 0) yield return new("input", ItemKind.Module, "Host text input · input.name");
                yield break;
            }
            expected = TextArgumentType(call, index);
        }
        else if (last is Plus or Minus or Star or Slash or Percent ||
            last == OpenParen && context is ConditionalReturnSyntax or ParenthesizedExpressionSyntax)
            expected = "int";
        else yield break;

        foreach (var symbol in Editor.GetVisibleSymbols(offset))
        {
            if (symbol.Kind is SymbolKind.Local or SymbolKind.Parameter)
            {
                var kind = TextType(symbol);
                if (expected is null || expected == kind)
                    yield return new(symbol.Name, ItemKind.Variable, kind ?? symbol.Kind.ToString());
            }
            else if (canInvoke && symbol.Kind == SymbolKind.Function && symbol.Name != "main" &&
                Tree.FindNode(symbol.Definition.Start) is FunctionSyntax helper && !ReferenceEquals(helper, fn) &&
                (expected == null || helper.ReturnType?.Text == expected))
                yield return new(symbol.Name, ItemKind.Function, SignatureFor(helper).Label);
        }
        if (canInvoke)
        {
            // Declarations above win over newer operations of the same name.
            foreach (var op in Selection == "text" ? TextCatalog.Operations : DataCatalog.Operations)
                if (expected == null || expected == Spelling(op.Result))
                    yield return new(op.Name, ItemKind.Function, SignatureFor(op).Label);
            if (Selection != "text" && (expected == null || expected == ReadText.Result))
                yield return new(ReadText.Name, ItemKind.Function, ReadText.Label);
        }
    }
}
