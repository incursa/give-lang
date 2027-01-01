// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Computation.Frozen;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // No project paths are opened by the server. Bind the same source snapshot
    // used for editor positions. Planning and host capabilities are separate.
    private ImmutableDictionary<TextSpan, string> localResults = ImmutableDictionary<TextSpan, string>.Empty;
    private ImmutableDictionary<TextSpan, string> localTypes = ImmutableDictionary<TextSpan, string>.Empty;
    private string? LocalTypeAt(TextSpan span) =>
        VerifiedGive && HasGenerics && Statements.OpenTypes.TryGetValue(span, out var open) ? open :
        SourceType(package == null ? localTypes.GetValueOrDefault(span) :
            package.Valid ? package.Current?.LocalTypeAt(uri, span) : null);
    private ImmutableDictionary<TextSpan, string> indexTypes = ImmutableDictionary<TextSpan, string>.Empty;
    private string? IndexTypeAt(TextSpan span) => package == null ? indexTypes.GetValueOrDefault(span) :
        package.Valid ? package.Current?.IndexTypeAt(uri, span) : null;
    private ImmutableDictionary<TextSpan, GiveOperator> operators = ImmutableDictionary<TextSpan, GiveOperator>.Empty;
    private GiveOperator? SelectionAt(TextSpan span) => package == null ? operators.GetValueOrDefault(span) :
        package.Valid ? package.Current?.OperatorAt(uri, span) : null;

    private ImmutableArray<Diagnostic> BindProject(bool checkFrozen)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(Tree.SourceText.Text) > 1 << 20)
                throw new InvalidDataException("Expected source up to 1 MiB.");
            if (Manifest != null)
                GiveProject.CheckUnifiedManifest(Manifest.TrimStart('\uFEFF'), Path.GetFileName(new Uri(uri).LocalPath));
        }
        catch (InvalidDataException error)
        {
            return [new("GVEDITOR", "Check the adjacent Give project. " + error.Message, new TextSpan(0, 0))];
        }
        if (ProofOnly && Tree.Tokens[0].Text == "namespace") return BindTheorems();
        if (IsFrozen) return BindFrozen(checkFrozen);
        var profile = SourceProfile.Analyze(Tree, "give");
        if (profile.Give != null) ApplyBinding(profile.Give);
        return profile.Diagnostics;
    }

    private bool readsConsoleInput;

    private void ApplyBinding(GiveBinding binding)
    {
        readsConsoleInput = binding.ReadsConsoleInput;
        constants = binding.Constants;
        localResults = binding.LocalResults;
        localTypes = binding.LocalTypes;
        boundCalls = binding.Calls;
        inferredArguments = binding.InferredArguments;
        indexTypes = binding.IndexTypes;
        operators = binding.Operators;
        operationContracts = binding.OperationContracts;
        textArguments = binding.TextArguments;
    }

    private bool StringIsAlias => !AllRecords().Any(t =>
        t.Kind != DeclarationKind.Static && t.Name.Text == "string");

    // Only called for a verified version and manifest after successful binding.
    public object DescribeGiveEntry()
    {
        if (ProofOnly) throw new RpcError(-32803, "A theorem file has no executable entry.");
        var main = Tree.Root.Functions.Single(f => f.Name.Text == "main");
        string result = main.ReturnType!.Text;
        if (readsConsoleInput) return new { inputs = 0, output = result, consoleApp = true, consoleInput = true };
        return new { inputs = main.Parameters.Length, output = result == "string" && StringIsAlias ? "text" : result,
            consoleApp = Tree.ImportsConsole };
    }

    // BindGive owns validity. These are editing hints for incomplete calls.
    private static readonly Signature[] GiveOperations =
    [
        .. DataCatalog.Operations.Where(o => o.Name != "ByteCount").Select(SignatureFor),
        new("Optional", ["int condition", "T value"], "TOption"),
        new("Resolve", ["TResult | TOption source", "T → U success", "int → U | () → U other"], "U"),
        new("Attempt", ["T value"], "TResult"),
        new("RotateLeft", ["integer value", "int bits"], "integer"),
        new("RotateRight", ["integer value", "int bits"], "integer"),
        new("CodePoint", ["int scalar"], "text"),
        new("CodePointAt", ["text input", "int index"], "int"),
        new("CodePointCount", ["text input"], "int"),
        new("ReplaceByte", ["bytes input", "int index", "int value"], "bytes"),
        new("Fold", ["int count", "T seed", "(T, int) → T step"], "T"),
        new("FoldBytes", ["bytes input", "T seed", "(T, int) → T step"], "T"),
        new("Require", ["int condition", "T value"], "T"),
        new("Recover", ["T attempt", "T fallback"], "T"),
        new("Decode", ["lines input", "Numbers.Int32 | Http.Status"], "ints"),
        new("Segments", ["bytes input", "int width"], "slices"),
        new("Packets", ["bytes input", "int limit"], "slices"),
        new("Slice", ["bytes | view | slices input", "int offset", "int length"], "view | slices"),
        new("ByteCount", ["bytes | view input"], "int"),
        new("ByteAt", ["bytes | view input", "int index"], "int"),
        new("Byte", ["int value"], "bytes"), new("Retain", ["view input"], "bytes"),
        new("SumBytes", ["slices input"], "ints"), new("Lengths", ["slices input"], "ints"),
        new("Take", ["ints input", "int count"], "ints"),
        new("Widen", ["int | ints input"], "long | longs"), new("Narrow", ["long input"], "int"),
        new("Sum", ["ints | longs input"], "long"),
        new("Indexed", ["ints | longs input"], "indexed"),
        new("Histogram", ["ints input", "int bins"], "counts"),
        .. new[] { "Map", "Filter", "CheckedMap", "CheckedFilter", "WrappingMap", "WrappingFilter",
            "CountWhere", "WrappingCountWhere" }.Select(name => new Signature(name,
                [name.EndsWith("Where", StringComparison.Ordinal) ? "slices input" : "ints input", "int → int"], "ints"))
    ];

    // Keep suggestions available while typing an incomplete statement.
    // Only the verified import in DescribeGiveEntry can select a console run.
    private bool ConsoleHints => Tree.ImportsConsole || Tree.Tokens
        .TakeWhile(t => t.Kind != OpenBrace).Select((t, i) => (t, i)).Any(pair =>
            pair.t.Text == "import" && Tree.Tokens.AsSpan()[pair.i..] is
            [_, { Text: "Give" }, { Kind: Dot }, { Text: "Console" }, { Kind: Semicolon }, ..]);

    private Signature? MemberHint(SyntaxToken method)
    {
        int dot = PreviousToken(method.Span.Start);
        if (dot < 1 || Tree.Tokens[dot].Kind != Dot) return null;
        var owner = Tree.Tokens[dot - 1].Text;
        if (owner == "Console" && ConsoleHints &&
            ConsoleOperations.Find("Console." + method.Text) is { } operation &&
            Tree.Root.Functions.FirstOrDefault(f => f.Span.Start <= method.Span.Start &&
                f.Span.End >= method.Span.End) is { } function)
            return ConsoleSignature(operation, function, function.DescendantNodes().OfType<LambdaSyntax>()
                .Any(l => l.Span.Start <= method.Span.Start && method.Span.End <= l.Span.End));
        if (AlternativeAt(method) is { Case: { } option } union)
            return AlternativeSignature(union.Type, option);
        if (ContractCall(method) is { } target) return OperationLabel(target.Function, LocalTypeAt(method.Span));
        var receiver = GiveReceiverInfo(dot);
        if (method.Text == "WithBit" && receiver.Word is { } word) return WithBitHint(word);
        var fn = GiveMethod(receiver.Owner, method);
        return fn == null ? null : MemberSignatureAt(fn, method);
    }

    private Signature? LambdaSignature(SymbolInfo? symbol)
    {
        if (symbol?.Kind != SymbolKind.Function ||
            Tree.FindNode(symbol.Definition.Start) is not LetSyntax { Expression: LambdaSyntax fn }) return null;
        var result = SourceType(package == null ? localResults.GetValueOrDefault(symbol.Definition) :
            package.Valid ? package.Current?.LocalResultAt(uri, symbol.Definition) : null);
        return new(symbol.Name, fn.Parameters.Select((p, i) => i < fn.ParameterTypes.Length
            ? $"{fn.ParameterTypes[i].Text} {p.Text}" : p.Text).ToArray(),
            result == "text" && StringIsAlias ? "string" : result);
    }

    private Signature? CallHint(InvocationSyntax call)
    {
        if (SourceCall(call.Name) is { } site)
            return site.Symbol == null ? null : CallSignature(site.Symbol.Declaration, call);
        if (VerifiedGive && HasGenerics && !call.IsMember &&
            SymbolAt(call.Name.Span.Start) is { Kind: SymbolKind.Parameter } slot && GiveDetail(slot) == "bool(int)")
            return new(call.Name.Text, ["int"], "bool");
        return BoundCallHint(call) ?? BasicCallHint(call);
    }
    private Signature? BoundCallHint(InvocationSyntax call) => FoldHint(call) ?? RecoveryHint(call) ?? CollectionHint(call);
    private Signature? BasicCallHint(InvocationSyntax call) => call.IsMember ? MemberHint(call.Name)
        : ConstructedRecord(call) is { } record ? Constructor(record)
        : LambdaSignature(SymbolAt(call.Name.Span.Start)) ?? GiveSignature(call.Name.Text, call);

    private Signature? GiveSignature(string name, InvocationSyntax? call = null)
    {
        Signature? Helper(FunctionSyntax fn)
        {
            // An omitted argument needs evidence at this exact call. Otherwise
            // an open result like K could resolve to an unrelated local record.
            if (fn.TypeParameter != null && call is { TypeArgument: null } && SignatureArgument(call) == null) return null;
            return call == null ? SignatureFor(fn) : CallSignature(fn, call);
        }

        if (!VerifiedGive && AmbiguousHelper(name)) return null;
        if (Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == name) is { } fn) return Helper(fn);
        if (Tree.Root.Types.FirstOrDefault(t => t.Name.Text == name) is { } type) return Constructor(type);
        foreach (var (_, declaration) in OtherSources())
            if (declaration is FunctionSyntax function && function.Name.Text == name) return Helper(function);
            else if (declaration is TypeDeclarationSyntax record && record.Name.Text == name) return package?.IsPort(record) == true ? null : Constructor(record);
        if (IsFrozen && !IsFrozenCollection && name == "FreezePages") return FreezePages;
        return GiveOperations.FirstOrDefault(s => s.Name == name);
    }

    private static string IntegerKind(IntegerSyntax i) =>
        DataCompiler.IntegerLiteralKind(i) is { } kind ? Spelling(kind) : "integer";

    // The binder records a result on the exact plus token only when it
    // formats the right int. A text result alone cannot distinguish a
    // typed append from text + text or a character conversion.
    private bool AppendsInt(SyntaxToken token) =>
        token.Kind == Plus && IsGive && VerifiedGive && LocalTypeAt(token.Span) == "text";

    private string GiveDetail(SymbolInfo symbol)
    {
        var declaration = Tree.FindNode(symbol.Definition.Start);
        if (declaration is FunctionSyntax fn)
        {
            int index = 0;
            while (index < fn.Parameters.Length && fn.Parameters[index].Span != symbol.Definition) index++;
            if (index >= 0 && index < fn.ParameterTypes.Length) return fn.ParameterTypes[index].Text;
        }
        if (declaration is LambdaSyntax lambda)
            for (int i = 0; i < Math.Min(lambda.Parameters.Length, lambda.ParameterTypes.Length); i++)
                if (lambda.Parameters[i].Span == symbol.Definition) return lambda.ParameterTypes[i].Text;
        if (declaration is SwitchArmSyntax && VerifiedGive && LocalTypeAt(symbol.Definition) is { } payload)
            return payload == "text" && StringIsAlias ? "string" : payload;
        if (declaration is LoopSyntax or RepeatSyntax)
        {
            if (VerifiedGive && LocalTypeAt(symbol.Definition) is { } item) return item;
            var keyword = declaration is LoopSyntax loop ? loop.Keyword : ((RepeatSyntax)declaration).Keyword;
            return keyword.Text == "foreach" ? "foreach item (unverified)" : "int";
        }
        // A template can have zero or several closed instances. Keep a
        // selected element open and honor concrete array and cast types.
        if (declaration is LetSyntax let && InVerifiedTemplate(symbol.Definition))
        {
            if (let.Expression is IndexExpressionSyntax access &&
                ArrayElement(IndexDescriptionType(access.Open.Span)) is { } element) return element;
            var hint = ValueHint(let.Expression, let.Expression.Span.End);
            if ((hint.Array ?? hint.Word) is { } known) return known;
        }
        // Prefer the bound value across grouping, field access, selections,
        // and aliases. Syntax is a fallback for an incomplete edit.
        if (declaration is LetSyntax binding && LocalTypeAt(symbol.Definition) is { } type)
            return type == "text" && binding.DeclaredType?.Text != "text" && StringIsAlias ? "string" : type;
        if (declaration is LetSyntax { DeclaredType: { } annotation }) return annotation.Text;
        if (declaration is LetSyntax { Expression: IntegerSyntax literal }) return IntegerKind(literal);
        if (declaration is LetSyntax { Expression: IndexExpressionSyntax selection })
            return IndexResult(selection.Open.Span) ?? symbol.Kind.ToString();
        if (declaration is LetSyntax { Expression: InvocationSyntax call })
            return ConstructedRecord(call)?.Name.Text ?? CallHint(call)?.Result ?? symbol.Kind.ToString();
        return symbol.Kind.ToString();
    }

    private string? GiveDescription(SyntaxToken token, SymbolInfo? symbol)
    {
        if (AppendsInt(token))
            return "Give · text + int → text\nAppends the right integer in decimal using invariant FormatInt. " +
                "Use parentheses to add first, as in \"Total: \" + (a + b).";
        if (Statements.ItemTypes.TryGetValue(token.Span, out var header))
        {
            var item = header.Item;
            if (!VerifiedGive || LocalTypeAt(item.Span) is not { } itemType)
                return $"Give · foreach item {item.Text} · unverified";
            var itemDetail = IterationArray(header.Keyword) is { } array ? $"read-only element of {array}" :
                itemType == "char" ? "one Unicode scalar" : "one byte from 0 to 255";
            return $"Give · {(token.Text == "var" ? "inferred" : "declared")} {itemType} {item.Text} · {itemDetail}";
        }
        if (token.Text == "var" && VerifiedGive &&
            Tree.FindNode(token.Span.Start) is LetSyntax { DeclaredType: null } binding &&
            binding.Span.Start == token.Span.Start && LocalTypeAt(binding.Name.Span) != null &&
            SymbolAt(binding.Name.Span.Start) is { Kind: SymbolKind.Local } localBinding)
            return $"Give · inferred {GiveDetail(localBinding)} {localBinding.Name}";
        if (token.Kind == Character && Lexer.TryCharacter(token.Text, out var scalar))
            return $"Give · char · Unicode scalar U+{scalar.Value:X4} · {scalar.Utf8SequenceLength} UTF-8 bytes";
        if (token.Kind == Number && Tree.FindNode(token.Span.Start) is IntegerSyntax literal &&
            DataCompiler.IntegerLiteralKind(literal) is { } kind)
            return $"Give · {Spelling(kind)} literal before conversion · {Integral.Width(Spelling(kind))} bits";
        if (DataCompiler.DecodeTextLiteral(token) is { } text)
        {
            static string Count(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
            string unit = token.Kind == TemplateText ? "string fragment" : "string";
            return $"Give · {unit} · {Count(Encoding.UTF8.GetByteCount(text), "UTF-8 byte")} · " +
                $"{Count(text.EnumerateRunes().Count(), "Unicode scalar")} · {Count(text.Length, "UTF-16 unit")}";
        }
        if (VerifiedGive && token.Text == "bool" && Tree.FindNode(token.Span.Start) is FieldSyntax field &&
            field.Type.Span == token.Span && Tree.Root.Types.Any(t => t.TypeParameter != null &&
                t.Span.Start < token.Span.Start && token.Span.End < t.Span.End))
            return "Give · bool · fixed Boolean field";
        if (ArraySlot(token) is { } slot)
        {
            string status = !VerifiedGive ? "unverified" :
                Tree.FindNode(slot.Span.Start) is InvocationSyntax ? "empty immutable array" : "immutable array";
            return $"Give · {slot.Text} · {status}";
        }
        if (token.Kind is OpenBracket or CloseBracket or DotDot && Tree.FindNode(token.Span.Start) is IndexExpressionSyntax access)
        {
            if (TableAt(access.Receiver) is { } table)
                return table.Kind == FrozenKind.Map
                    ? $"Give · {table.Second} · frozen map lookup by {table.First} key"
                    : $"Give · {table.First} · frozen array element at an int position";
            return IndexDescriptionType(access.Open.Span) switch
            {
                { } array when ArrayElement(array) is { } element => VerifiedGive
                    ? $"Give · {element} · one element of {array}. An invalid index fails with Bounds." : null,
                "text" when VerifiedGive && access.Range != null =>
                    "Give · text · Unicode scalar range s[start..end] with the end excluded. " +
                    "The start defaults to 0 and the end to CodePointCount(s). " +
                    "Reversed or out-of-bounds endpoints fail with Bounds.",
                "char" => "Give · char · one Unicode scalar. Use CodePointCount for positions. A missing element fails with Bounds.",
                "bit" => "Give · bit · index 0 is the least significant bit. An invalid position fails with Bounds.",
                "int" => "Give · int · one byte (0–255). A missing element fails with Bounds.",
                "view" => "Give · view · byte range with the end excluded. Use Retain(view) to copy the selected bytes.",
                _ => null
            };
        }
        if (token.Kind == Caret && Tree.FindNode(token.Span.Start) is IndexEndpointSyntax { FromEnd: not null })
        {
            int open = PreviousToken(token.Span.Start);
            if (frozenCollections != null && open >= 0 && Tree.FindNode(Tree.Tokens[open].Span.Start) is IndexExpressionSyntax indexed &&
                TableAt(indexed.Receiver) != null)
                return "Give · ^1 is the last frozen array element. ^0 is out of bounds.";
            return IndexDescriptionType(token.Span) switch
            {
                { } array when ArrayElement(array) != null => VerifiedGive
                    ? $"Give · {array} · ^1 is the last element. ^0 fails with Bounds." : null,
                "text" when VerifiedGive =>
                    "Give · text range · ^n counts Unicode scalars from the end. ^0 is the end boundary. " +
                    "Use [^1..] for the last scalar as text.",
                "char" => "Give · ^1 is the last Unicode scalar. ^0 fails with Bounds.",
                "bit" => "Give · ^1 is the most significant bit. ^0 fails with Bounds.",
                "int" => "Give · ^1 is the last byte. ^0 fails with Bounds.",
                "view" => "Give · distance in bytes from the current end. ^0 is the end boundary.",
                _ => null
            };
        }
        if (token.Kind != Identifier) return null;
        if (OutcomeAnnotation(token) is { } annotationDetail) return annotationDetail;
        if (GenericDescription(token, symbol) is { } generic) return generic;
        if (symbol?.Kind == SymbolKind.Constant &&
            Tree.FindNode(symbol.Definition.Start) is FunctionSyntax { ConstantKeyword: not null } constant)
            return ConstantDescription(uri, constant);
        if (LambdaSignature(symbol) is { } local)
            return $"Give · {local.Label} · local function, captures the binding at its declaration";
        if (symbol?.Kind == SymbolKind.Local && !VerifiedGive &&
            Tree.FindNode(symbol.Definition.Start) is LetSyntax { DeclaredType: { } annotation })
            return $"Give · declared {annotation.Text} {symbol.Name} · unverified";
        if (symbol?.Kind is SymbolKind.Local or SymbolKind.Parameter)
            return $"{(WritableParameter(symbol) ? "mut " : "")}{GiveDetail(symbol)} {symbol.Name}";
        if (Tree.FindNode(token.Span.Start) is StatementSyntax statement && statement switch
            {
                LoopSyntax loop => token.Span == loop.Keyword.Span,
                RepeatSyntax repeat => token.Span == repeat.Keyword.Span,
                WhileSyntax cursor => token.Span == cursor.Name.Span,
                _ => false
            })
        {
            if (statement is WhileSyntax)
                return "Give · Advance the int cursor on every path back to the test. Use a positive step or guard a saved step before adding it. The exclusive bound stays fixed.";
            if (statement is LoopSyntax { Initial: not null } or RepeatSyntax { Initial: not null })
                return "Give · Evaluate the starting index and exclusive int bound once. An empty interval runs zero steps.";
            if (token.Text != "foreach")
                return "Give · Count from zero. Evaluate the exclusive int bound once. A nonpositive bound runs zero steps.";
            if (IterationArray(token) is { } array)
                return $"Give · Visit the original {array} in order. Each item is read-only. " +
                    "Replacing the source local leaves this traversal unchanged.";
            return (VerifiedGive ? LocalTypeAt(statement.Name.Span) : null) switch
            {
                "char" => "Give · Read a string once. Each visited Unicode scalar is a char. No normalization.",
                "int" => "Give · Read a byte sequence once. Each visited byte is an int from 0 to 255.",
                _ => "Give · Visit the items of an owned array, text or a byte sequence."
            };
        }
        if (Tree.FindNode(token.Span.Start) is StatementSyntax exit &&
            exit is LoopExitSyntax or TransferSyntax && token.Span == exit.Name.Span)
            return token.Text == "break" ? "Give · Keep earlier updates and stop before the next item of the innermost loop."
                : "Give · Keep earlier updates and skip to the next item of the innermost loop.";
        if (token.Text == "Console" && ConsoleHints)
            return "Give.Console · Ordered output, styles, capability checks and Unicode text. Use main() without a parameter for input.";
        if (Tree.FindNode(token.Span.Start) is InvocationSyntax call && call.Name.Span == token.Span &&
            BoundCallHint(call) is { } typed) return "Give · " + typed.Label;
        if (MemberHint(token) is { } hint) return "Give · " + hint.Label + ConsoleDescription(hint.Name);
        int prior = PreviousToken(token.Span.Start);
        if (prior >= 0 && Tree.Tokens[prior].Kind == Dot) return null;
        // Imported templates have already been matched to a parsed use.
        if (templates?.ContainsKey(token.Text) == true) return null;
        if (GiveSignature(token.Text) is { Constant: false } signature) return "Give · " + signature.Label;
        if (PrimitiveHint(token.Text) is { } detail) return "Give · " + detail;
        return symbol == null ? null : $"{symbol.Kind} {symbol.Name}";
    }

    // Completion replaces the identifier only. Keep any existing brackets,
    // including when comments separate them from the type being edited.
    private bool KeepsArraySuffix(int previous) => Tree.Tokens.AsSpan()[(previous + 1)..] is
        [{ Kind: OpenBracket }, ..] or [{ Kind: Identifier }, { Kind: OpenBracket }, ..];

    private IEnumerable<Suggestion> GiveSuggestions(FunctionSyntax? fn, int previous, int offset)
    {
        var last = previous < 0 ? EndOfFile : Tree.Tokens[previous].Kind;
        // An incomplete package may have lost the imported angle grammar.
        // Never offer top-level declarations at a selector in a broken body.
        if (fn == null && package != null && !VerifiedGive && last == Dot) yield break;
        // Replacing a field type's head preserves its written arguments.
        // Only suggest visible record templates of the same arity.
        if (fn == null && VerifiedGive &&
            Tree.Tokens.AsSpan()[(previous + 1)..] is [{ Kind: Identifier } head, { Kind: Less }, ..] &&
            Tree.FindNode(head.Span.Start) is FieldSyntax field && field.Type.Span.Start == head.Span.Start &&
            field.Type.Text.IndexOf('<') == head.Text.Length && field.Type.Text.EndsWith('>'))
        {
            var arguments = field.Type.Text[(head.Text.Length + 1)..^1];
            bool pair = TypeEnd(arguments, 0) < arguments.Length;
            var owner = Tree.Root.Types.FirstOrDefault(t => t.Fields.Contains(field));
            foreach (var type in Tree.Root.Types.Concat(TemplateTypes()))
                if (type.Kind == DeclarationKind.Record && !ReferenceEquals(type, owner) &&
                    type.TypeParameter is { } slots && slots.Text.Contains(',') == pair)
                    yield return new(type.Name.Text, ItemKind.Class, $"record {type.Name.Text}<{arguments}>");
            yield break;
        }
        if (fn == null && (last is OpenBrace or Semicolon or Less or Comma ||
            previous >= 0 && Tree.Tokens[previous].Text == "private" &&
            Tree.FindNode(Tree.Tokens[previous].Span.Start) is FieldSyntax { IsPrivate: true }) &&
            Tree.Root.Types.FirstOrDefault(t => t.TypeParameter != null &&
                t.Span.Start < offset && offset < t.Span.End) is { TypeParameter: { } variable })
        {
            foreach (var name in TypeNames(variable))
                yield return new(name.Text, ItemKind.Class, "Record type parameter");
            if (last is OpenBrace or Semicolon or Identifier)
            {
                yield return new("int", ItemKind.Class, "Integer field or array element");
                if (!variable.Text.Contains(',') && !KeepsArraySuffix(previous))
                    yield return new("bool", ItemKind.Class, "Boolean field (scalar only)");
            }
            yield break;
        }
        if (last is Less or Comma && TypePosition(previous) is { } slot)
        {
            foreach (var item in GenericArguments(fn, slot.Position)) yield return item;
            yield break;
        }
        if (fn == null || previous < 0 || Tree.Tokens[previous].Span.Start <= fn.Name.Span.End && last != Equal ||
            last is OpenParen or Comma && Tree.FindNode(Tree.Tokens[previous].Span.Start) is FunctionSyntax or LambdaSyntax)
        {
            if (fn?.TypeParameter is { } parameter && last is OpenParen or Comma)
            {
                foreach (var name in TypeNames(parameter))
                    yield return new(name.Text, ItemKind.Class, "Generic parameter type");
                if (KeepsArraySuffix(previous))
                {
                    yield return new("int", ItemKind.Class, "Integer array element");
                    yield break;
                }
                yield return new("bool", ItemKind.Class, "Choice condition");
                foreach (var item in CollectionParameters(parameter)) yield return item;
                yield break;
            }
            if (fn == null || offset == fn.Span.Start)
                yield return new("const", ItemKind.Keyword, "Name a closed constant expression");
            if (fn == null)
            {
                yield return new("static", ItemKind.Keyword, "Group functions in a static class");
                if (Tree.Tokens[0].Text == "namespace")
                {
                    yield return new("public", ItemKind.Keyword, "Expose a declaration");
                    yield return new("internal", ItemKind.Keyword, "Share with imports in this package");
                    yield return new("private", ItemKind.Keyword, "Keep a declaration in its namespace or type");
                    if (!Tree.Root.Functions.Any(f => f.Span.Start < offset) && !Tree.Root.Types.Any(t => t.Span.Start < offset))
                        yield return new("import", ItemKind.Keyword, "Import a namespace");
                }
            }
            if (fn == null && (previous < 0 || last == Semicolon || last == CloseBrace ||
                Tree.Tokens[previous].Text is "private" or "internal" or "public") &&
                !Tree.Root.Types.Any(t => t.Span.Start < offset && offset < t.Span.End))
            {
                if (previous < 0) yield return new("namespace", ItemKind.Keyword, "Name a library or application");
                yield return new("record", ItemKind.Keyword, "Group immutable fields");
                yield return new("union", ItemKind.Keyword, "Declare a closed set of alternatives");
                yield return new("shape", ItemKind.Keyword, "Describe shared fields and requirements");
                yield return new("interface", ItemKind.Keyword, "Declare an opt-in contract");
            }
            if (StringIsAlias)
                yield return new("string", ItemKind.Class, "Unicode string · same type as text");
            foreach (var kind in Enum.GetValues<TextKind>())
                if (kind != TextKind.Record && !(fn?.Name.Text == "main" && kind == TextKind.View))
                {
                    var spelling = Spelling(kind);
                    if (!Integral.Extended(spelling) || !AllRecords().Any(t => t.Name.Text == spelling))
                        yield return new(spelling, ItemKind.Class, PrimitiveHint(spelling) ?? "Give type");
                }
            foreach (var type in AllRecords())
                yield return new(type.Name.Text, ItemKind.Class,
                    type.IsUnion ? "Union" : type.TypeParameter == null ? type.Kind.ToString() : "record " + RecordLabel(type));
            yield break;
        }
        var at = Tree.Tokens[previous];
        var node = Tree.FindNode(at.Span.Start);
        // A local function has a new set of loop targets. Its captures
        // remain available as expressions, never as writable locals.
        var lambda = fn.DescendantNodes().OfType<LambdaSyntax>().LastOrDefault(l =>
            l.Arrow.End <= at.Span.Start && (at.Span.End < l.Span.End ||
                at.Span.End == l.Span.End && last != CloseBrace));
        var enclosing = (lambda?.Body ?? fn).DescendantNodes().OfType<StatementSyntax>().LastOrDefault(s =>
            s is LoopSyntax or RepeatSyntax or WhileSyntax && s.Span.Start <= at.Span.Start &&
            (at.Span.End < s.Span.End || at.Span.End == s.Span.End &&
                (last != CloseBrace || Tree.MissingTokens.Any(t => t.Kind == CloseBrace && t.Span.Start == s.Span.End))));
        if (HasUpdates && Updates.Calls.TryGetValue(at.Span, out var markedCall))
        {
            if (lambda == null)
                foreach (var place in WritablePlaces(markedCall, offset)) yield return place;
            yield break;
        }
        if (enclosing is LoopSyntax or RepeatSyntax)
        {
            var keyword = enclosing is RepeatSyntax repeat ? repeat.Keyword : ((LoopSyntax)enclosing).Keyword;
            if (last == OpenParen && ReferenceEquals(node, enclosing))
            {
                bool each = keyword.Text == "foreach";
                yield return new("var", ItemKind.Keyword, "Infer the loop variable type");
                if (each && IterationArray(keyword) is { } array && LocalTypeAt(enclosing.Name.Span) is { } element)
                {
                    yield return new(element, ItemKind.Class, $"Read-only element of {array}");
                    yield break;
                }
                yield return new("int", ItemKind.Keyword, each ? "An integer element or a byte" : "A counted index");
                if (each)
                {
                    yield return new("char", ItemKind.Keyword, "A Unicode scalar from text or char[]");
                    // An incomplete header has no binding. Offer local type
                    // names without claiming the sequence yields that type.
                    if (!VerifiedGive && Tree.Root.UsesArrays)
                        foreach (var record in Tree.Root.Types.Where(t => t.Kind == DeclarationKind.Record &&
                            t.TypeParameter == null && !t.Name.IsMissing))
                            yield return new(record.Name.Text, ItemKind.Class, "Local record type");
                }
                yield break;
            }
            if (keyword.Text == "foreach" && enclosing.Name.Span == at.Span)
            {
                yield return new("in", ItemKind.Keyword, "Choose an owned array, text, bytes or a byte view");
                yield break;
            }
            if (node is LoopExitSyntax && last == CloseParen)
            {
                yield return new("continue", ItemKind.Keyword, "Skip the rest of this iteration");
                yield return new("break", ItemKind.Keyword, "Stop before the next item");
                yield break;
            }
        }
        // Statement completions follow the lexical context. An expression
        // arm and the brace of an interpolated hole still expect a value.
        bool inside = enclosing switch
        {
            LoopSyntax l => at.Span.End >= l.BodyStart,
            RepeatSyntax r => at.Span.End >= r.Body.Name.Span.End,
            WhileSyntax w => at.Span.End >= w.Body.Name.Span.End,
            _ => false
        };
        if ((last == Semicolon && (enclosing == null || inside)) ||
            (last == CloseBrace && node is BlockSyntax or LoopSyntax or LoopExitSyntax or ReturnArmSyntax or RegionSyntax) ||
            (last == OpenBrace && node is not (ConditionalExpressionSyntax or InterpolationSyntax)))
        {
            if (inside)
            {
                yield return new("continue", ItemKind.Keyword, "Skip the rest of this visit");
                yield return new("break", ItemKind.Keyword, "Stop the innermost loop");
            }
            if (fn.Name.Text == "main" && ConsoleHints && lambda == null)
                yield return new("Console", ItemKind.Class, "Ordered output · Write or WriteLine");
            yield return new("var", ItemKind.Keyword, "Bind a value");
            if (!HasGenerics)
            {
                if (StringIsAlias) yield return new("string", ItemKind.Class, "Initialize a string local");
                foreach (var kind in Enum.GetValues<TextKind>())
                {
                    if (kind == TextKind.Record) continue;
                    var spelling = Spelling(kind);
                    if (!Integral.Extended(spelling) || !AllRecords().Any(t => t.Name.Text == spelling))
                        yield return new(spelling, ItemKind.Class, PrimitiveHint(spelling) ?? "Initialize a typed local");
                }
                foreach (var type in AllRecords().Where(t => t.Kind == DeclarationKind.Record && t.TypeParameter == null))
                    yield return new(type.Name.Text, ItemKind.Class, "Initialize a record local");
            }
            yield return new("for", ItemKind.Keyword, "Count from an int start to an exclusive bound");
            yield return new("while", ItemKind.Keyword, "Advance an int cursor toward a fixed exclusive bound");
            yield return new("foreach", ItemKind.Keyword, "Visit an owned array, text or a byte sequence");
            if (fn.MutParameter == null || lambda != null)
                yield return new("return", ItemKind.Keyword, "Return from this function");
            if (lambda == null && (HasUpdates || package?.Valid == true))
            {
                if (fn.MutParameter is int slotIndex && (uint)slotIndex < (uint)fn.Parameters.Length)
                    yield return new(fn.Parameters[slotIndex].Text, ItemKind.Variable, "Assign the next value");
                var helpers = Tree.Root.Functions.Concat(OtherSources().Select(d => d.Declaration).OfType<FunctionSyntax>());
                foreach (var update in helpers.Where(f => f.MutKeyword != null && f != fn))
                    yield return new(update.Name.Text, ItemKind.Function, SignatureFor(update).Label);
                if (AllRecords().Any(t => GiveMethods(t, offset).Any(m => m.MutParameter == 0)))
                    yield return new("mut", ItemKind.Keyword, "Update the receiver of an operation");
            }
            yield return new("if", ItemKind.Keyword, "Select an alternative");
            foreach (var local in Editor.GetVisibleSymbols(offset).Where(s => s.Kind == SymbolKind.Local &&
                (lambda == null || s.Definition.Start >= lambda.Body.Span.Start) &&
                Tree.FindNode(s.Definition.Start) is LetSyntax))
                yield return new(local.Name, ItemKind.Variable, "Assign the next value");
            yield break;
        }
        if (last == Dot && previous > 0)
        {
            var receiver = Tree.Tokens[previous - 1];
            if (receiver.Text == "Console" && ConsoleHints)
            {
                bool statement = previous >= 2 && Tree.Tokens[previous - 2].Kind is OpenBrace or Semicolon or CloseBrace;
                foreach (var operation in ConsoleOperations.All.OrderBy(op => op.Name, StringComparer.Ordinal))
                    if (statement == (operation.Role == ConsoleRole.Output) &&
                        ConsoleSignature(operation, fn, lambda != null) is { } hint)
                        yield return new(operation.Name, ItemKind.Function, hint.Label + ConsoleDescription(hint.Name));
            }
            else if (receiver.Text is "Numbers" or "Http")
                yield return new(receiver.Text == "Numbers" ? "Int32" : "Status", ItemKind.Field, "Give decoder");
            else if (CaseQualifier(receiver) is { } union)
            {
                foreach (var option in union.Cases)
                    yield return new(option.Name.Text, ItemKind.Function, AlternativeSignature(union, option).Label);
            }
            else if (GiveReceiverInfo(previous) is { Owner: { } owner })
            {
                bool receiverUpdate = HasUpdates && previous >= 2 && Updates.Calls.ContainsKey(Tree.Tokens[previous - 2].Span);
                bool statement = previous >= 2 && Tree.Tokens[previous - 2].Kind is OpenBrace or Semicolon or CloseBrace;
                foreach (var suggestion in RecordMembers(owner, offset, Tree.Tokens[previous + 1], fn,
                    receiver.Text == "self", receiverUpdate, statement)) yield return suggestion;
            }
            else if (GiveReceiverInfo(previous).Word is { } word)
                yield return new("WithBit", ItemKind.Function, WithBitHint(word).Label);
            yield break;
        }
        if (frozenCollections != null && last == OpenBracket && Tree.FindNode(at.Span.Start) is IndexExpressionSyntax frozen &&
            TableAt(frozen.Receiver) is { } table)
        {
            if (table.Kind == FrozenKind.Array) yield return new("^", ItemKind.Keyword, "Count from the last frozen array element");
        }
        else if (last is OpenBracket or DotDot)
        {
            var receiver = GiveReceiverInfo(previous);
            // Index facts are keyed by the opening bracket, never the separator.
            var kind = node is IndexExpressionSyntax access ? IndexDescriptionType(access.Open.Span) : null;
            bool bits = kind == "bit" || receiver.Word != null;
            yield return new("^", ItemKind.Keyword, kind switch
            {
                "text" => "Count Unicode scalars from the end. ^0 is the end boundary.",
                "char" => "Count Unicode scalars from the end. ^1 selects the last scalar.",
                _ when bits => "Count from the high bit. ^1 is the most significant bit.",
                _ => "Measure an int distance from the current end"
            });
            if (last == OpenBracket && !bits && receiver.Array == null && ArrayElement(kind) == null)
                yield return new("..", ItemKind.Keyword, kind switch
                {
                    "text" or "char" => "Start a text range at Unicode scalar position zero",
                    "int" or "view" => "Borrow a byte range starting at zero",
                    _ => "Start a text or byte range at zero"
                });
        }
        if (ConsoleHints && fn.ConstantKeyword == null && last is not (OpenBracket or DotDot))
            yield return new("Console", ItemKind.Class, fn.Name.Text == "main" && lambda == null
                ? "Console input, capabilities and Unicode text" : "Measure Unicode text");
        var (call, index) = InvocationAt(previous);
        if (IsFrozen && !IsFrozenCollection && index == 1 && call?.Name.Text == "FreezePages")
        {
            foreach (var page in Tree.Root.Functions.Where(IsPage))
                yield return new(page.Name.Text, ItemKind.Function, SignatureFor(page).Label);
            yield break;
        }
        if (index == 1 && call?.Name.Text == "Decode")
        {
            yield return new("Numbers.Int32", ItemKind.Module, "Signed decimal records");
            yield return new("Http.Status", ItemKind.Module, "HTTP status records");
            yield break;
        }
        if (index == 2 && call?.Name.Text is "Fold" or "FoldBytes")
        {
            bool alias = StringIsAlias;
            string? Canonical(string? type) => alias && type == "string" ? "text" : type;
            var records = AllRecords().ToArray();
            bool Scalar(string? type) => type is "int" or "long" or "bool" or "bytes" or "text" ||
                Integral.Extended(type) && !records.Any(t => t.Name.Text == type);
            var flat = records.Where(t => t.Kind == DeclarationKind.Record && t.TypeParameter == null &&
                package?.IsPort(t) != true && t.Fields.All(f => Scalar(Canonical(f.Type.Text)) || f.Type.Text == "lines"))
                .Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            // Use the same checked state as signature help. Only incomplete
            // calls need a hint from their seed expression.
            string? Hint(SyntaxNode node) => node switch
            {
                ComputedArgumentSyntax a => Hint(a.Expression),
                ParenthesizedExpressionSyntax p => Hint(p.Expression),
                IntegerSyntax i => IntegerKind(i),
                BinaryExpressionSyntax binary => SelectionAt(binary.Operator.Span)?.Result,
                UnaryExpressionSyntax { Operator.Kind: Plus or Minus } u => Hint(u.Operand),
                TextLiteralSyntax { Token.Kind: Character } => "char",
                TextLiteralSyntax or TemplateSyntax => "text",
                IndexExpressionSyntax selector => IndexResult(selector.Open.Span),
                ReferenceExpressionSyntax r => Hint(r.Reference),
                ReferenceSyntax { Port: null, Name.Text: "true" or "false" } => "bool",
                TypeTestExpressionSyntax => "bool",
                ReferenceSyntax { Port: null } r when SymbolAt(r.Name.Span.Start) is { Kind: SymbolKind.Parameter or SymbolKind.Local } s
                    => Canonical(GiveDetail(s)),
                InvocationSyntax i when CallBinding(i) is { } fact => fact.ResultType,
                InvocationSyntax { IsMember: false } i when flat.Contains(i.Name.Text) => i.Name.Text,
                InvocationSyntax { IsMember: false } i => Canonical(CallHint(i)?.Result),
                _ => null
            };
            string? seed = (VerifiedGive ? LocalTypeAt(call.Name.Span) : null) ??
                (call.Arguments.Length < 2 ? null : Hint(call.Arguments[1]));
            bool Known(string? type) => Scalar(type) || type != null && flat.Contains(type);
            foreach (var helper in Tree.Root.Functions.Concat(OtherSources().Select(d => d.Declaration).OfType<FunctionSyntax>()))
                if (helper != fn && helper.Name.Text != "main" &&
                    helper.ParameterTypes is [var state, { Text: "int" }] &&
                    Canonical(state.Text) is { } kind && Known(kind) && Canonical(helper.ReturnType?.Text) == kind &&
                    (!Known(seed) || seed == kind || seed == "int" && kind == "long"))
                    yield return new(helper.Name.Text, ItemKind.Function, SignatureFor(helper).Label);
            yield break;
        }
        bool stage = index == 1 && call != null && GiveSignature(call.Name.Text)?.Parameters.LastOrDefault() == "int → int";
        Suggestion NameHint(FunctionSyntax target, string path) => target.ConstantKeyword == null
            ? new(target.Name.Text, ItemKind.Function, SignatureFor(target).Label)
            : new(target.Name.Text, ItemKind.Constant, ConstantLabel(target), ConstantSummary(path, target.Name.Span));
        foreach (var helper in Tree.Root.Functions)
            if (helper != fn && helper.MutParameter == null && helper.Name.Text != "main" &&
                (VerifiedGive || !AmbiguousHelper(helper.Name.Text)) && (!stage ||
                helper is { ReturnType.Text: "int", ParameterTypes: [{ Text: "int" }] }))
                yield return NameHint(helper, uri);
        foreach (var (source, declaration) in OtherSources())
            if (declaration is FunctionSyntax { MutParameter: null } other && (!stage ||
                other is { ReturnType.Text: "int", ParameterTypes: [{ Text: "int" }] }))
                yield return NameHint(other, source.Path);
        if (stage) yield break;
        yield return new("if", ItemKind.Keyword, "Choose a value from two expressions");
        yield return new("true", ItemKind.Keyword, "Boolean value");
        yield return new("false", ItemKind.Keyword, "Boolean value");
        foreach (var symbol in Editor.GetVisibleSymbols(offset))
            if (LambdaSignature(symbol) is { } localFn)
                yield return new(symbol.Name, ItemKind.Function, localFn.Label);
            else if (symbol.Kind is SymbolKind.Local or SymbolKind.Parameter)
                yield return new(symbol.Name, ItemKind.Variable, GiveDetail(symbol));
        foreach (var type in AllRecords())
            if (type.Kind == DeclarationKind.Static) yield return new(type.Name.Text, ItemKind.Class, "Static functions");
            else if (type.IsUnion) yield return new(type.Name.Text, ItemKind.Class, "Closed union");
            else if (package?.IsPort(type) != true && Constructor(type) is { } constructor)
                yield return new(type.Name.Text, ItemKind.Constructor, constructor.Label);
        if (Tree.FindNode(offset) is InvocationSyntax active && active.Name.Span.Start <= offset &&
            offset <= active.Name.Span.End && ArrayElement(active.Name.Text) == null && BoundCallHint(active) is { } typed)
            yield return new(typed.Name, ItemKind.Function, typed.Label);
        foreach (string name in new[] { "Append", "ReplaceAt" })
            yield return new(name, ItemKind.Function, ArrayOperation(name, "T[]").Label);
        yield return new("Count", ItemKind.Function, "int Count(lines | T[] items)");
        foreach (var op in GiveOperations)
            yield return new(op.Name, ItemKind.Function, op.Label, op.Name == "FormatInt"
                ? "Formats a signed 32-bit integer as decimal text. Use FormatInt(n) + \" units\" when the number comes first."
                : null);
    }
}
