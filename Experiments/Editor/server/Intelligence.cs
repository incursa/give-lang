// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    private sealed record Signature(string Name, string[] Parameters, string? Result = null, bool Constant = false)
    {
        public string Label => Constant ? $"const {Result} {Name}" :
            $"{(Result is null ? "" : Result + " ")}{Name}({string.Join(", ", Parameters)})";
    }

    private static readonly Signature[] TypedBuiltins =
    [
        new("add", ["int left", "int right"]), new("check", ["int value"]), new("fail", []),
        new("opaque", ["int value"]), new("read", ["resource"]), new("write", ["resource", "int value"]),
        new("value", ["nominal value"])
    ];

    private static Signature SignatureFor(FunctionSyntax fn, SyntaxToken? argument = null)
    {
        string? variable = fn.TypeParameter?.Text;
        string name = variable == null ? fn.Name.Text : $"{fn.Name.Text}<{argument?.Text ?? variable}>";
        string Type(string type) => ApplyArgument(type, variable, argument?.Text);
        var parameters = fn.Parameters.Select((p, i) => i < fn.ParameterTypes.Length
            ? $"{(i == fn.MutParameter ? "mut " : "")}{Type(fn.ParameterTypes[i].Text)} {p.Text}" : p.Text);
        return new(name, parameters.ToArray(), Type(fn.ReturnType?.Text ?? "fn"), fn.ConstantKeyword != null);
    }

    private Signature? Constructor(TypeDeclarationSyntax type) => type.Kind switch
    {
        DeclarationKind.Record when type.IsUnion => null,
        DeclarationKind.Record when ImportedRecord(type.Name.Text)?.Fields.Any(f => f.IsPrivate) == true => null,
        DeclarationKind.Record when IsGive && VerifiedGive && type.BaseType != null =>
            new(RecordLabel(type), Lineage(type).Reverse().SelectMany(t => t.Fields)
                .Select(f => $"{f.Type.Text} {f.Name.Text}").ToArray()),
        DeclarationKind.Record => new(RecordLabel(type), type.Fields.Select(f => $"{f.Type.Text} {f.Name.Text}").ToArray()),
        DeclarationKind.Nominal => new(type.Name.Text, ["int value"]),
        _ => null
    };

    private static readonly Signature[] LegacyBuiltins =
    [
        new("add", ["left", "right"]), new("check", ["value"]), new("fail", []),
        new("opaque", ["value"]), new("read", ["resource"]), new("write", ["resource", "value"])
    ];

    private static Signature[] Operations(bool typed) => typed ? TypedBuiltins : LegacyBuiltins;

    // Work on real tokens, including when the parser inserted a closing delimiter at EOF.
    private int PreviousToken(int offset)
    {
        int low = 0, high = Tree.Tokens.Length - 1;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Tree.Tokens[mid].Span.Start < offset) low = mid + 1;
            else high = mid;
        }
        return low - 1;
    }

    private bool InLiteral(int offset)
    {
        var token = Tree.FindToken(offset);
        if (token.Kind is TemplateText or TemplateEnd or HoleStart ||
            token.Kind is Character or QuotedText or TemplateStart or HoleEnd && token.Span.Start < offset) return true;
        // At the end of a missing quote, EOF or the next token owns the cursor.
        int i = PreviousToken(offset);
        if (i < 0 || Tree.Tokens[i].Span.End != offset) return false;
        var previous = Tree.Tokens[i];
        if (previous.Kind is TemplateText or TemplateStart or HoleEnd) return true;
        if (previous.Kind == Character)
            return previous.Text.Length == 1 || !previous.Text.EndsWith('\'');
        return previous.Kind == QuotedText && Tree.Diagnostics.Any(d => d.Code == "MS1003" &&
            d.Span.Start == previous.Span.Start);
    }

    private bool InComment(int offset) => Tree.FindToken(offset).LeadingTrivia.Any(t =>
        t.Span.Start < offset && (t.Kind switch
        {
            TriviaKind.LineComment => offset <= t.Span.End,
            TriviaKind.BlockComment => offset < t.Span.End || offset == t.Span.End &&
                (t.Text.Length < 4 || !t.Text.EndsWith("*/", StringComparison.Ordinal)),
            _ => false
        }));

    private (InvocationSyntax? Call, int Argument) InvocationAt(int previous)
    {
        int argument = 0, depth = 0, holes = 0;
        for (int i = previous; i >= 0; i--)
        {
            var token = Tree.Tokens[i];
            // An enclosing call cannot dictate the type of an interpolation.
            // Skip completed holes when locating the next outer argument.
            if (token.Kind == HoleEnd) { holes++; continue; }
            if (token.Kind == HoleStart)
            {
                if (holes == 0) return default;
                holes--;
                continue;
            }
            if (holes > 0) continue;
            // A nested call can end before a decoder or stage argument.
            if (IsGive && token.Kind is CloseParen or CloseBracket) { depth++; continue; }
            if (depth != 0)
            {
                if (token.Kind is OpenParen or OpenBracket) depth--;
                continue;
            }
            // A completed conditional argument owns both braced arms.
            // Skip its exact span without crossing unrelated block boundaries.
            if (IsGive && token.Kind == CloseBrace && Tree.FindNode(token.Span.Start) is ConditionalExpressionSyntax choice &&
                choice.Span.End == token.Span.End)
            {
                i = PreviousToken(choice.Span.Start) + 1;
                continue;
            }
            // A range endpoint is independent of the surrounding call's
            // active argument, even while the closing bracket is missing.
            if (token.Kind is OpenBracket or DotDot) return default;
            switch (token.Kind)
            {
                case Comma:
                    // A closed type list belongs to its inner invocation.
                    // Its comma does not advance an enclosing value call.
                    if (IsGive && HasGenerics && Tree.FindNode(token.Span.Start) is InvocationSyntax nested &&
                        OwnsParameter(nested.TypeArgument, token.Span)) break;
                    argument++;
                    break;
                case OpenParen:
                    var parent = Tree.FindNode(token.Span.Start);
                    if (IsFrozen && parent is ParenthesizedExpressionSyntax) continue;
                    return (parent as InvocationSyntax, argument);
                case CloseParen or Semicolon or OpenBrace or CloseBrace or Equal or Return: return default;
            }
        }
        return default;
    }

    public object? SignatureHelp(JsonElement position)
    {
        int offset = Offset(position);
        if (InComment(offset) || InLiteral(offset)) return null;
        var (call, argument) = InvocationAt(PreviousToken(offset));
        if (call is null || call.Name.IsMissing) return null;
        if (InTheorem(offset) && (!VerifiedTheorems || call.TypeArgument == null)) return null;
        bool typed = Tree.Root.Functions.Any(f => f.ReturnType != null && f.Span.Start <= offset && offset <= f.Span.End);
        // Forward declarations are visible even if the current invocation is unfinished.
        Signature? signature = IsGive ? CallHint(call) :
            IsTextProfile ? TextSignature(call) :
            call.IsCall ? null : Operations(typed).FirstOrDefault(s => s.Name == call.Name.Text);
        if (!IsTextProfile && signature is null && (typed || call.IsCall) && SymbolAt(call.Name.Span.Start) is { } symbol)
        {
            signature = Tree.FindNode(symbol.Definition.Start) switch
            {
                FunctionSyntax fn => SignatureFor(fn),
                TypeDeclarationSyntax type when typed => Constructor(type),
                _ => null
            };
        }
        if (signature is null || signature.Constant) return null;
        Signature[] options = signature.Name == "Console.WriteLine" && IsGive && ConsoleHints
            ? [signature, new("Console.WriteLine", [])] : [signature];
        int active = options.Length > 1 && call.Arguments.Length == 1 ? 1 : 0;
        return new
        {
            signatures = options.Select(s => new { label = s.Label, parameters = s.Parameters.Select(label => new { label }) }),
            activeSignature = active, activeParameter = Math.Min(argument, Math.Max(0, options[active].Parameters.Length - 1))
        };
    }

    // LSP uses separate numeric enums for completion items and outline symbols.
    private enum ItemKind { Function = 3, Constructor = 4, Field = 5, Variable = 6, Class = 7, Module = 9, Keyword = 14, Constant = 21 }
    private enum OutlineKind { Namespace = 3, Property = 7, Field = 8, Interface = 11, Function = 12, Variable = 13, Constant = 14, Struct = 23 }
    private sealed record Suggestion(string Label, ItemKind Kind, string Detail,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Documentation = null)
    {
        public object? TextEdit { get; init; }
    }

    // The server owns syntactic context. Only the trusted local client reads
    // an adjacent manifest, and only for a real host-argument position.
    public string? HostArgument(JsonElement position)
    {
        int offset = Offset(position);
        if (IsTextProfile || InComment(offset)) return null;
        int dot = PreviousToken(offset);
        if (dot >= 0 && Tree.Tokens[dot].Kind == Identifier && Tree.Tokens[dot].Span.End >= offset) dot--;
        if (dot < 3 || Tree.Tokens[dot].Kind != Dot || Tree.Tokens[dot - 2].Kind != OpenParen) return null;
        var (call, argument) = InvocationAt(dot);
        if (argument != 0 || call is not { IsCall: false } ||
            !Tree.Root.Functions.Any(f => f.ReturnType != null && f.Span.Start <= call.Span.Start && call.Span.Start < f.Span.End))
            return null;
        return (call.Name.Text, Tree.Tokens[dot - 1].Text) switch
        {
            ("read", "input") => "input",
            ("write", "output") => "output",
            _ => null
        };
    }

    public object[] Completions(JsonElement position, IReadOnlyDictionary<string, Document> documents)
    {
        int offset = Offset(position);
        if (InComment(offset) || InLiteral(offset) || InTheorem(offset)) return [];
        int previous = PreviousToken(offset);
        var replacement = new TextSpan(offset, 0);
        var word = previous < 0 ? null : Tree.Tokens[previous];
        if (word != null && word.Span.End >= offset &&
            (word.Kind == Identifier || SyntaxFacts.IsKeyword(word.Kind)))
        {
            replacement = word.Span;
            previous--;
        }
        else if (Tree.FindToken(offset) is { Kind: Identifier } next && next.Span.Start == offset)
            replacement = next.Span;
        string prefix = Tree.SourceText.Text[replacement.Start..offset];
        var range = Range(replacement);
        var suggestions = IsGive && previous >= 0 && Tree.Tokens[previous].Kind == OpenParen &&
            KeyAt(Tree.Tokens[previous].Span) is { } clause
            ? KeySuggestions(clause, replacement, documents) : Suggestions(previous, offset);
        if (IsGive && !VerifiedGive && previous > 0 && Tree.Tokens[previous].Kind == Dot &&
            offset == replacement.End && !suggestions.Any())
            suggestions = UnfinishedMembers(previous, replacement, documents);
        return suggestions
            .Where(s => s.Label.Length > 0 && s.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(s => s.Label)
            .Select(s => s with { TextEdit = new { range, newText = s.Label } })
            .ToArray();
    }

    private IEnumerable<Suggestion> Suggestions(int previous, int offset)
    {
        var last = previous >= 0 ? Tree.Tokens[previous].Kind : EndOfFile;
        bool openAtEnd = offset == Tree.SourceText.Text.Length &&
            Tree.MissingTokens.Any(t => t.Kind == CloseBrace && t.Span.Start == offset);
        var fn = Tree.Root.Functions.Concat(Tree.Root.Types.SelectMany(t => t.Members))
            .FirstOrDefault(f => f.Span.Start <= offset &&
            (offset < f.Span.End || offset == f.Span.End && openAtEnd));
        if (fn?.ReturnType != null && last is CloseBrace or Else &&
            (!IsTextProfile || IsDataProfile || IsGive))
        {
            if (last == CloseBrace && fn.DescendantNodes().OfType<ConditionalReturnSyntax>()
                .Any(choice => choice.Then.Span.End == Tree.Tokens[previous].Span.End))
            {
                yield return new("else", ItemKind.Keyword, "Return the other alternative");
                yield break;
            }
            if (last == CloseBrace && fn.DescendantNodes().OfType<BranchSyntax>()
                .Any(branch => branch.Then.Span.End == Tree.Tokens[previous].Span.End))
                yield return new("else", ItemKind.Keyword, "Choose the other path");
            if (last == Else)
            {
                // A value choice requires an opening brace after else.
                if (Tree.FindNode(Tree.Tokens[previous].Span.Start) is ConditionalReturnSyntax or BranchSyntax)
                    yield return new("if", ItemKind.Keyword, "Test another condition");
                yield break;
            }
        }
        if (IsGive)
        {
            foreach (var item in GiveSuggestions(fn, previous, offset)) yield return item;
            yield break;
        }
        if (IsTextProfile)
        {
            foreach (var item in TextSuggestions(fn, previous, offset)) yield return item;
            yield break;
        }
        bool typed = fn?.ReturnType != null;
        var (call, argument) = InvocationAt(previous);
        if (call is { IsCall: false, Name.Text: "read" or "write" } && argument == 0)
        {
            if (typed && last == OpenParen)
                yield return call.Name.Text == "read" ? new("input", ItemKind.Module, "Host input · input.name") :
                    new("output", ItemKind.Module, "Host output · output.name");
            yield break;
        }
        if (last == Dot)
        {
            if (previous > 0 && Tree.Tokens[previous - 1] is { Kind: Identifier } receiver)
                foreach (var item in Members(receiver)) yield return item;
            yield break;
        }

        if (fn is null || previous < 0 || Tree.Tokens[previous].Span.Start <= fn.Name.Span.End ||
            (last is OpenParen or Comma && Tree.FindNode(Tree.Tokens[previous].Span.Start) is FunctionSyntax))
        {
            if (fn is null && !Tree.Root.Types.Any(t => t.Span.Start <= offset && offset < t.Span.End))
            {
                if (last != Serial)
                {
                    yield return new("serial", ItemKind.Keyword, "Require prior sibling success");
                    if (Tree.Root.Functions.All(f => f.Span.Start >= offset))
                        foreach (var keyword in new[] { "type", "record", "shape", "interface" })
                            yield return new(keyword, ItemKind.Keyword, "Type declaration");
                }
                if (Tree.Root.Types.IsEmpty && Tree.Root.Functions.All(f => f.ReturnType is null))
                    yield return new("fn", ItemKind.Keyword, "Function with named output ports");
            }
            if (typed || fn is null && Tree.Root.Functions.All(f => f.ReturnType != null))
            {
                yield return new("int", ItemKind.Class, "Signed 32-bit integer");
                foreach (var type in Editor.GetVisibleSymbols(offset).Where(s => s.Kind == SymbolKind.Type))
                    yield return new(type.Name, ItemKind.Class, "Declared type");
            }
            yield break;
        }

        // Declaration slots introduce a new name. They cannot consume an existing value.
        if (last is Let or Serial or Par or If ||
            last == Identifier && Tree.Tokens[previous].Text == "var" && typed ||
            last == OpenBrace && previous > 0 && Tree.Tokens[previous - 1].Kind == Return)
            yield break;

        if (last is OpenBrace or CloseBrace or Semicolon)
        {
            yield return new(typed ? "var" : "let", ItemKind.Keyword, "Bind a value");
            yield return new("serial", ItemKind.Keyword, "Require prior sibling success");
            yield return new("par", ItemKind.Keyword, "Allow independent work to overlap");
            yield return new("if", ItemKind.Keyword, "Conditional work");
            yield return new("return", ItemKind.Keyword, "Return from this function");
            yield break;
        }

        bool initializer = last == Equal && Tree.FindNode(Tree.Tokens[previous].Span.Start) is LetSyntax;
        bool canInvoke = initializer || last == Return && fn.ConditionalReturn != null;
        if (canInvoke)
        {
            if (!typed) yield return new("call", ItemKind.Keyword, "Invoke a function");
            foreach (var op in Operations(typed)) yield return new(op.Name, ItemKind.Function, op.Label);
        }
        foreach (var symbol in Editor.GetVisibleSymbols(offset))
        {
            if (symbol.Kind is SymbolKind.Parameter or SymbolKind.Local)
            {
                if (last != Call && (typed || !initializer))
                    yield return new(symbol.Name, ItemKind.Variable, symbol.Kind.ToString());
            }
            else if (typed ? canInvoke : last == Call)
            {
                var declaration = Tree.FindNode(symbol.Definition.Start);
                if (declaration is FunctionSyntax target && !ReferenceEquals(target, fn))
                    yield return new(symbol.Name, ItemKind.Function, SignatureFor(target).Label);
                if (typed && declaration is TypeDeclarationSyntax type && Constructor(type) is { } constructor)
                    yield return new(symbol.Name, ItemKind.Constructor, constructor.Label);
            }
        }
    }

    private IEnumerable<Suggestion> Members(SyntaxToken receiver)
    {
        var symbol = SymbolAt(receiver.Span.Start) ?? Editor.GetVisibleSymbols(receiver.Span.Start)
            .FirstOrDefault(s => s.Name == receiver.Text && s.Kind is SymbolKind.Local or SymbolKind.Parameter);
        if (symbol is null) yield break;
        var declaration = Tree.FindNode(symbol.Definition.Start);
        SyntaxToken? typeName = null;
        if (declaration is FunctionSyntax fn)
        {
            int i = 0;
            while (i < fn.Parameters.Length && fn.Parameters[i].Span != symbol.Definition) i++;
            if (i >= 0 && i < fn.ParameterTypes.Length) typeName = fn.ParameterTypes[i];
        }
        else if (declaration is LetSyntax { Expression: InvocationSyntax call })
        {
            if (call.IsCall)
            {
                if (SymbolAt(call.Name.Span.Start) is { Kind: SymbolKind.Function } target &&
                    Tree.FindNode(target.Definition.Start) is FunctionSyntax callee)
                    foreach (var port in callee.Returns)
                        if (SymbolAt(port.Name.Span.Start)?.Definition == port.Name.Span)
                            yield return new(port.Name.Text, ItemKind.Field, "Result port");
                yield break;
            }
            typeName = call.Name;
        }
        if (typeName != null && SymbolAt(typeName.Span.Start) is { Kind: SymbolKind.Type } owner &&
            Tree.FindNode(owner.Definition.Start) is TypeDeclarationSyntax type)
            foreach (var field in type.Fields)
                if (SymbolAt(field.Name.Span.Start)?.Definition == field.Name.Span)
                    yield return new(field.Name.Text, ItemKind.Field, $"{field.Type.Text} · {type.Name.Text} field");
    }

    public IEnumerable<object> References(JsonElement position, bool includeDeclaration,
        IReadOnlyDictionary<string, Document> documents)
    {
        int offset = Offset(position);
        if (ProofSite(offset))
        {
            foreach (var link in ProofReferences(offset, includeDeclaration, documents)) yield return link;
            yield break;
        }
        if (ReferenceAt(offset, out var source) is not { } symbol) yield break;
        // Foreign declarations retain their own coordinates. Equal offsets in
        // unrelated files never identify the same declaration.
        if (includeDeclaration && package?.Run?.IsModuleSource(source) == true &&
            OtherSources().FirstOrDefault(d => d.Source.Path == source).Source is { } pinned)
            yield return GiveLocation(pinned, symbol.Definition);
        IEnumerable<Document> candidates = package?.Valid == true &&
            (HasGenerics || symbol.Kind is SymbolKind.Function or SymbolKind.Constant or SymbolKind.Field or SymbolKind.Type)
            ? package.Members.Select(path => documents[path]).Where(d => d.uri == source ||
                d.OtherSources().Any(t => t.Source.Path == source))
            : [this];
        foreach (var doc in candidates)
        foreach (var token in doc.Tree.Tokens)
        {
            if (token.Kind != Identifier || token.Text != symbol.Name ||
                !includeDeclaration && doc.uri == source && token.Span == symbol.Definition) continue;
            if (doc.ReferenceAt(token.Span.Start, out var path) == symbol && path == source)
                yield return new { doc.uri, range = doc.Range(token.Span) };
        }
    }

    public IEnumerable<object> Symbols(bool hierarchical)
    {
        foreach (var node in Tree.Root.ChildNodes())
        {
            if (node is TheoremSyntax && !VerifiedTheorems) continue;
            var (name, kind) = node switch
            {
                TheoremSyntax theorem => (theorem.Name, OutlineKind.Property),
                FunctionSyntax fn => (fn.Name, fn.ConstantKeyword == null ? OutlineKind.Function : OutlineKind.Constant),
                TypeDeclarationSyntax type => (type.Name, type.Kind == DeclarationKind.Interface ? OutlineKind.Interface : OutlineKind.Struct),
                _ => throw new InvalidOperationException("Unexpected declaration.")
            };
            if (name.IsMissing) continue;
            var children = new List<object>();
            var parent = Describe(name, kind, node.Span, null, children);
            if (node is TheoremSyntax proof)
                foreach (var p in proof.Parameters)
                    children.Add(Describe(p, OutlineKind.Variable, p.Span, name.Text, []));
            if (node is FunctionSyntax function)
                foreach (var p in function.Parameters)
                    if (!p.IsMissing) children.Add(Describe(p, OutlineKind.Variable, p.Span, name.Text, []));
            foreach (var child in node.DescendantNodes())
            {
                var (token, childKind) = child switch
                {
                    FunctionSyntax method => (method.Name, OutlineKind.Function),
                    CallStatementSyntax or LoopExitSyntax or AssignmentSyntax or BlockSyntax or
                        BranchSyntax or TransferSyntax => (null, default(OutlineKind)),
                    RepeatSyntax repeat => (repeat.Name, OutlineKind.Variable),
                    LoopSyntax loop => (loop.Name, OutlineKind.Variable),
                    FieldSyntax field => (field.Name, OutlineKind.Field),
                    PortSyntax port => (port.Name, OutlineKind.Property),
                    LetSyntax { Expression: LambdaSyntax } local when IsGive => (local.Name, OutlineKind.Function),
                    LetSyntax local => (local.Name, OutlineKind.Variable),
                    StatementSyntax block => (block.Name, OutlineKind.Namespace),
                    _ => (null, default(OutlineKind))
                };
                if (token is { IsMissing: false })
                    children.Add(Describe(token, childKind, child.Span, name.Text, []));
            }
            yield return parent;
            if (!hierarchical)
                foreach (var item in children) yield return item;
        }

        object Describe(SyntaxToken token, OutlineKind kind, TextSpan span, string? containerName, List<object> children) =>
            hierarchical
                ? new { name = token.Text, kind, range = Range(span), selectionRange = Range(token.Span), children }
                : new { name = token.Text, kind, location = new { uri, range = Range(token.Span) }, containerName };
    }
}
