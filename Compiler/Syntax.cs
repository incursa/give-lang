// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Monad.Compiler;

/// <summary>Half-open UTF-16 code unit range in a source snapshot.</summary>
public readonly record struct TextSpan
{
    public int Start { get; }
    public int Length { get; }
    public int End => Start + Length;

    public TextSpan(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length > int.MaxValue - start) throw new ArgumentOutOfRangeException(nameof(length));
        Start = start;
        Length = length;
    }

    public static TextSpan FromBounds(int start, int end) => new(start, checked(end - start));
}

public sealed record Diagnostic(string Code, string Message, TextSpan Span)
{
    // A binding hint for the current source span. No executable or wire change.
    [JsonIgnore] public string? SuggestedConversion { get; internal init; }
}
public enum TokenKind
{
    Bad, EndOfFile, Identifier, Number, Fn, Let, Call, Serial, Par, If, Else, Return,
    OpenParen, CloseParen, OpenBrace, CloseBrace, Comma, Semicolon, Dot, Equal, Minus, Less,
    Plus, Star, Slash, Percent, Ampersand, Pipe, Caret, ShiftLeft, ShiftRight, UnsignedShiftRight,
    Greater, Not, LessEqual, GreaterEqual, EqualEqual, NotEqual, AndAlso, OrElse, QuotedText,
    TemplateStart, TemplateText, HoleStart, HoleEnd, TemplateEnd,
    OpenBracket, CloseBracket, DotDot, Character, Tilde
}

public enum TriviaKind { Whitespace, LineBreak, LineComment, BlockComment }
public sealed record SyntaxTrivia(TriviaKind Kind, string Text, TextSpan Span);
public sealed record SyntaxToken(TokenKind Kind, string Text, TextSpan Span,
    ImmutableArray<SyntaxTrivia> LeadingTrivia, bool IsMissing = false)
{
    // Kept relative to the token so a relocated source module shares the same spelling.
    internal StringFragment? Fragment { get; init; }
    // Token copies retain the original loop grammar during module relocation.
    internal bool LegacyForeach { get; init; }
    public TextSpan FullSpan => LeadingTrivia.IsDefaultOrEmpty ? Span :
        TextSpan.FromBounds(LeadingTrivia[0].Span.Start, Span.End);
}

public sealed record LexResult(ImmutableArray<SyntaxToken> Tokens, ImmutableArray<Diagnostic> Diagnostics);
public abstract record SyntaxNode(TextSpan Span);
/// <summary>Untyped proof declaration. Rewrite is the direction token of an explicit rewrite directive.</summary>
public sealed record TheoremSyntax(SyntaxToken Keyword, SyntaxToken Name, ImmutableArray<SyntaxToken> ParameterTypes,
    ImmutableArray<SyntaxToken> Parameters, ExpressionSyntax Conclusion, ImmutableArray<ExpressionSyntax> Premises,
    ImmutableArray<ExpressionSyntax> Steps, SyntaxToken? Rewrite, TextSpan Span) : SyntaxNode(Span);
public sealed record CompilationUnitSyntax(ImmutableArray<FunctionSyntax> Functions, TextSpan Span) : SyntaxNode(Span)
{
    public ImmutableArray<TheoremSyntax> Theorems { get; init; } = [];
    public ImmutableArray<TypeDeclarationSyntax> Types { get; init; } = [];

    /// <summary>Includes trailing commas in dormant Give declarations and calls.</summary>
    [JsonIgnore]
    public bool UsesTrailingComma { get; init; }

    /// <summary>Use original syntax, including helpers that are never instantiated.</summary>
    [JsonIgnore]
    public bool UsesTrailingCommaOrGenericForeach =>
        UsesTrailingComma || Functions.Any(DataCompiler.UsesGenericForeach);

    /// <summary>An open foreach over an array obtained from a parameter, even in an unused helper.</summary>
    [JsonIgnore]
    public bool UsesForeachProjection => Functions.Any(DataCompiler.UsesForeachProjection);

    /// <summary>Closed alternatives in source, including unused declarations and switches.</summary>
    [JsonIgnore]
    public bool UsesUnions => Types.Any(t => t.IsUnion) || this.DescendantNodes().Any(n => n is SwitchExpressionSyntax);

    /// <summary>A direct tail call with a syntactically bounded int argument.</summary>
    [JsonIgnore]
    public bool UsesBoundedTailCalls => Functions.Any(DataCompiler.HasBoundedReturn);

    /// <summary>A cursor loop with an inferred iteration bound.</summary>
    [JsonIgnore]
    public bool UsesCursorLoops => this.DescendantNodes().Any(n => n is WhileSyntax);

    /// <summary>An explicit initial index other than the legacy literal zero.</summary>
    [JsonIgnore]
    public bool UsesCountedStart => this.DescendantNodes().Any(n =>
        n is RepeatSyntax { Initial: not null } or LoopSyntax { Initial: not null });

    /// <summary>Pure local statements in a helper with one type parameter.</summary>
    [JsonIgnore]
    public bool UsesGenericStatements => Functions.Any(DataCompiler.UsesGenericStatements);

    /// <summary>Check source declarations before closing templates or pruning unused helpers.</summary>
    [JsonIgnore]
    public bool UsesExtendedCollections => UsesGenericStatements ||
        Types.Any(t => t.TypeParameter is { } parameter && !parameter.Text.Contains(',') &&
            t.Fields.Any(member => member.IsPrivate || member.Type.Text is "int" or "int[]" or "bool")) ||
        Functions.Any(f => f.TypeParameter is { } parameter && !parameter.Text.Contains(',') &&
            (f.ReturnType?.Text == "int[]" || f.ParameterTypes.Any(p => p.Text == "int[]") ||
             DataCompiler.UsesGuardedForeach(f) || UsesCollectionOperations(f)));

    private static bool UsesCollectionOperations(FunctionSyntax f)
    {
        // Older generic foreach bodies already supported addition. Keep their
        // source profiles and pins when they use that original form.
        bool addition = false;
        foreach (var node in f.DescendantNodes())
        {
            if (node is InvocationSyntax { IsMember: false, TypeArgument: null, Name.Text: "int[]" } or
                BinaryExpressionSyntax { Operator.Kind: TokenKind.Minus }) return true;
            if (node is BinaryExpressionSyntax { Operator.Kind: TokenKind.Plus }) addition = true;
        }
        return addition && !DataCompiler.UsesGenericForeach(f);
    }

    /// <summary>Source feature, including helpers with no reachable specialization.</summary>
    [JsonIgnore]
    public bool UsesClosedGenerics => UsesGenericRecords || Functions.Any(f => f.TypeParameter != null);

    [JsonIgnore]
    public bool UsesGenericRecords => Types.Any(t => t.TypeParameter != null);

    /// <summary>A constructed record stored in a field, including in an unused declaration.</summary>
    [JsonIgnore]
    public bool UsesNestedRecordFields => Types.Any(t => t.Fields.Any(m => m.Type.Text.Contains('<')));

    /// <summary>Record source requirements include dormant declarations and constructors.
    /// Specializing T[] with a record argument does not change an older source profile.</summary>
    [JsonIgnore]
    public bool RequiresRecordSyntax => UsesFieldEquality || UsesNestedRecordFields || Functions.Any(UsesFixedArguments) ||
        UsesArrayType(static token => token?.Text.EndsWith(">[]", StringComparison.Ordinal) == true);

    [JsonIgnore]
    public bool UsesFieldEquality => Types.Any(t => t.EqualityField != null);

    [JsonIgnore]
    public bool UsesFieldOrdinal => Types.Any(t => t.OrdinalField != null);

    internal static bool UsesFixedArguments(FunctionSyntax f) =>
        f.TypeParameter is { } parameter && !parameter.Text.Contains(',') &&
        (FixedPort(f.ReturnType) || f.ParameterTypes.Any(FixedPort) ||
         f.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.TypeArgument?.Text.Contains(',') == true));

    private static bool FixedPort(SyntaxToken? token) => token != null &&
        (token.Text is "string" or "text" || token.Text.Contains(','));

    /// <summary>Includes an uncalled two-parameter declaration.</summary>
    [JsonIgnore]
    public bool UsesGenericPairs => Types.Any(t => t.TypeParameter?.Text.Contains(',') == true) ||
        Functions.Any(f => f.TypeParameter?.Text.Contains(',') == true);

    /// <summary>Source requires inline predicates or the extended grammar for
    /// Boolean unary array templates, including dormant declarations.</summary>
    [JsonIgnore]
    public bool UsesPredicates => this.DescendantNodes().Any(n => n switch
    {
        ComputedArgumentSyntax { Expression: LambdaSyntax } => true,
        FunctionSyntax f => f.ParameterTypes.Any(t => t.Text == "bool(int)") ||
            ArrayPredicate(f) && (!f.Body.IsEmpty || f.DescendantNodes().Any(term => term is
                ReferenceSyntax { Name.Text: "true" or "false" } or UnaryExpressionSyntax { Operator.Kind: TokenKind.Not } or
                BinaryExpressionSyntax { Operator.Kind: TokenKind.AndAlso or TokenKind.OrElse })),
        _ => false
    });

    internal static bool ArrayPredicate(FunctionSyntax f) =>
        f.TypeParameter is { } parameter && !parameter.Text.Contains(',') && f.ReturnType?.Text == "bool" &&
        f.ParameterTypes.Any(p => p.Text == parameter.Text + "[]");

    /// <summary>Source feature even when a marked helper or call is dormant.</summary>
    [JsonIgnore]
    public bool UsesUpdates => this.DescendantNodes().Any(n => n is
        FunctionSyntax { MutKeyword: not null } or InvocationSyntax { MutKeyword: not null });

    // This survives projection of an assignment to the loop update expression.
    [JsonIgnore]
    public bool UsesExtendedStatements => Functions.Any(f => DataCompiler.TryGenericGuardTail(f, out _)) ||
        this.DescendantNodes().Any(n => n is
        WhileSyntax or BinaryExpressionSyntax { UpdateSuffix: not null } or BlockSyntax { Name.Kind: TokenKind.Return } or
        ReturnArmSyntax { IsShorthand: true } or
        RepeatSyntax { Initial: not null } or LoopSyntax { Initial: not null } or
        RepeatSyntax { DeclaredType.Text: "char" } or LoopSyntax { DeclaredType.Text: "char" });

    /// <summary>An explicit local type is a source requirement even in a dormant body.</summary>
    [JsonIgnore]
    public bool UsesTypedLocals => this.DescendantNodes().Any(n => n is LetSyntax { DeclaredType: not null });

    // Historical executable source units use column zero as their count.
    // An open template gets its storage policy from the unit that closes it.
    internal bool LegacyColumns { get; init; }

    // Keep the caller's historical serial rule when an archived unit is
    // relocated beside fresh code. The callee may have a different origin.
    internal CompilationUnitSyntax WithArchivedCalls() => this with
    {
        Functions = [.. Functions.Select(f => f with { LegacySerialCalls = true })]
    };

    /// <summary>Source-only feature, even in an uncalled helper or an unused field.</summary>
    [JsonIgnore]
    public bool UsesArrays => UsesArrayType(static token => token?.Text.EndsWith("[]", StringComparison.Ordinal) == true);

    private bool UsesArrayType(Func<SyntaxToken?, bool> matches) => this.DescendantNodes().Any(n => n switch
    {
        FieldSyntax f => matches(f.Type),
        TheoremSyntax t => t.ParameterTypes.Any(matches),
        FunctionSyntax f => matches(f.ReturnType) || f.ParameterTypes.Any(matches),
        InvocationSyntax c => matches(c.Name),
        LambdaSyntax l => l.ParameterTypes.Any(matches),
        LetSyntax local => matches(local.DeclaredType),
        _ => false
    });

    // Every source identifier in this scope, for fresh private layout names.
    internal ImmutableHashSet<string>? RecordSourceNames { get; init; }

    // Legacy lowerers must never silently discard a requirement.
    internal Diagnostic? GiveContractDiagnostic()
    {
        var node = this.DescendantNodes().FirstOrDefault(n => n is
            TypeDeclarationSyntax { TypeParameter: not null } or FunctionSyntax { TypeParameter: not null } or InvocationSyntax { TypeArgument: not null } or
            FunctionSyntax { ConstantKeyword: not null } or FunctionSyntax { Requires: not null } or FunctionSyntax { Ensures: not null } or
            LetSyntax { DeclaredType: not null } or TheoremSyntax or LambdaSyntax or BlockSyntax or LoopSyntax or CallStatementSyntax or TypeDeclarationSyntax { Kind: DeclarationKind.Static } or
            ConditionSyntax { TestType: not null } or TypeTestExpressionSyntax or InvocationSyntax { IsMember: true } or
            TypeDeclarationSyntax { EqualityField: not null } or
            TypeDeclarationSyntax { Kind: DeclarationKind.Record, Requirements.IsEmpty: false } or
            TypeDeclarationSyntax { Members.IsEmpty: false } or
            TypeDeclarationSyntax { Operations.IsEmpty: false } or TypeDeclarationSyntax { Methods.IsEmpty: false } or
            TypeDeclarationSyntax { Overrides.IsEmpty: false });
        if (node is LetSyntax { DeclaredType: { } type }) return new("GV2011", "Typed locals require Give v3.", type.Span);
        if (node is TheoremSyntax) return new("GV2011", "Theorems require Give v3.", node.Span);
        return node == null ? null : new("GV2011", "Constants, function contracts and operations require Give v3.", node.Span);
    }
}
public enum DeclarationKind { Nominal, Record, Shape, Interface, Static }
public sealed record FieldSyntax(SyntaxToken Type, SyntaxToken Name, TextSpan Span) : SyntaxNode(Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPrivate { get; init; }
}
public sealed record UnionCaseSyntax(SyntaxToken Name, ImmutableArray<FieldSyntax> Parameters, TextSpan Span)
    : SyntaxNode(Span);
public sealed record OperationSyntax(FunctionSyntax Signature, SyntaxToken? Default, TextSpan Span) : SyntaxNode(Span);
public sealed record OverrideSyntax(SyntaxToken Operation, SyntaxToken Implementation, TextSpan Span) : SyntaxNode(Span);
public sealed record TypeDeclarationSyntax(SyntaxToken Name, SyntaxToken? UnderlyingType, TextSpan Span) : SyntaxNode(Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? TypeParameter { get; init; }
    // Assigned only by scalar relocation. A nominal argument must remain
    // in its owner's type space even if the lookup produced a whole record.
    internal object? PackageOrigin { get; init; }
    public DeclarationKind Kind { get; init; }
    // Ordinary records have no alternatives. The syntax walkers must be
    // able to enumerate Cases on any type, including a damaged declaration.
    [JsonInclude, JsonPropertyName("Cases"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ImmutableArray<UnionCaseSyntax>? UnionAlternatives { get; init; }
    [JsonIgnore] public ImmutableArray<UnionCaseSyntax> Cases => UnionAlternatives ?? [];
    [JsonIgnore] public bool IsUnion => UnionAlternatives.HasValue;
    public ImmutableArray<SyntaxToken> Interfaces { get; init; } = [];
    public SyntaxToken? BaseType { get; init; }
    public ImmutableArray<FunctionSyntax> Members { get; init; } = [];
    public ImmutableArray<OperationSyntax> Methods { get; init; } = [];
    public ImmutableArray<OverrideSyntax> Overrides { get; init; } = [];
    public ImmutableArray<SyntaxToken> Operations { get; init; } = [];
    public ImmutableArray<SyntaxToken> Requirements { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? EqualityField { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? OrdinalField { get; init; }
    public ImmutableArray<FieldSyntax> Fields { get; init; } = [];
}
public sealed record FunctionSyntax(SyntaxToken Name, ImmutableArray<SyntaxToken> Parameters,
    ImmutableArray<StatementSyntax> Body, ImmutableArray<PortSyntax> Returns, TextSpan Span) : SyntaxNode(Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MutParameter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? MutKeyword { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? TypeParameter { get; init; }
    internal string? ClosedType { get; init; }
    internal IReadOnlyDictionary<int, string>? ForwardedArguments { get; init; }
    internal IReadOnlyDictionary<int, SyntaxToken>? LocalPorts { get; init; }
    internal string? TemplateOwner { get; init; }
    // Retained names occupy one namespace segment even for a specialized
    // function. Binder keys cannot be guessed in a source invocation.
    internal string? ClosedLabel { get; init; }
    internal string BodyName => ClosedLabel ?? Name.Text;

    // An omitted member modifier retains the original public-by-owner rule.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? AccessKeyword { get; init; }
    // Explicit arithmetic declarations share the ordinary body grammar.
    // Name is the retained helper identity. This token is the source spelling.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? OperatorToken { get; init; }
    internal string? DeclaringType { get; init; }
    internal object? PackageOrigin { get; init; }
    internal bool LegacySerialCalls { get; init; }
    internal bool StringAlias { get; init; }
    internal ImmutableHashSet<string>? PrimitiveAliases { get; init; }
    public bool VisibleMember(bool samePackage, string? enclosingType = null) => AccessKeyword?.Text switch
    {
        "private" => samePackage && DeclaringType != null && DeclaringType == enclosingType,
        "internal" => samePackage,
        _ => true
    };
    public ConditionSyntax? Requires { get; init; }
    public ConditionSyntax? Ensures { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? ConstantKeyword { get; init; }
    public SyntaxToken? SerialKeyword { get; init; }
    public SyntaxToken? ReturnType { get; init; }
    public ImmutableArray<SyntaxToken> ParameterTypes { get; init; } = [];
    public ReferenceSyntax? ScalarReturn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionSyntax? ReturnExpression { get; init; }
    public ConditionalReturnSyntax? ConditionalReturn { get; init; }
}
public sealed record ConditionalReturnSyntax(ConditionSyntax Condition, ReturnArmSyntax Then,
    ReturnArmSyntax Else, TextSpan Span) : SyntaxNode(Span);
public sealed record ConditionSyntax(ArgumentSyntax Left, SyntaxToken? Less, IntegerSyntax? Limit,
    TextSpan Span) : SyntaxNode(Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? TestType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReferenceSyntax? LimitReference { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionSyntax? LimitExpression { get; init; }

    // The residual operand of a cursor guard still obeys the bool rule
    // for &&, even when lowered to a single branch.
    [JsonIgnore] internal bool LogicalOperand { get; init; }
    internal bool Computed => Left is ComputedArgumentSyntax || LimitExpression != null;

    // Keep the original reference and integer leaves for navigation. The binders
    // can use one ordinary expression tree without re-parsing either operand.
    internal ExpressionSyntax AsExpression()
    {
        static ExpressionSyntax Wrap(ReferenceSyntax reference) =>
            new ReferenceExpressionSyntax(reference, reference.Span);
        var left = Left is ComputedArgumentSyntax arg ? arg.Expression : Wrap((ReferenceSyntax)Left);
        if (Less == null) return left;
        var right = LimitExpression ?? Limit ?? Wrap(LimitReference!);
        return new BinaryExpressionSyntax(left, Less, right, Span);
    }
}
public sealed record ReturnArmSyntax(ImmutableArray<StatementSyntax> Body, ReferenceSyntax? Reference,
    ExpressionSyntax? Expression, TextSpan Span) : SyntaxNode(Span)
{
    [JsonIgnore] public bool IsShorthand { get; internal init; }
    public ConditionalReturnSyntax? ConditionalReturn { get; init; }
}
public sealed record PortSyntax(SyntaxToken Name, ReferenceSyntax Value, TextSpan Span) : SyntaxNode(Span);
// Plain references remain leaves in both legacy and typed argument lists.
// For a computed argument Name anchors its first token, never a name to resolve.
[JsonDerivedType(typeof(ReferenceSyntax), "Reference")]
[JsonDerivedType(typeof(ComputedArgumentSyntax), "Computed")]
public abstract record ArgumentSyntax(SyntaxToken Name, SyntaxToken? Port, TextSpan Span) : SyntaxNode(Span);
public sealed record ReferenceSyntax(SyntaxToken Name, SyntaxToken? Port, TextSpan Span) : ArgumentSyntax(Name, Port, Span);
public sealed record ComputedArgumentSyntax(SyntaxToken Name, ExpressionSyntax Expression)
    : ArgumentSyntax(Name, null, Expression.Span);

[JsonDerivedType(typeof(BlockSyntax), "Block")]
[JsonDerivedType(typeof(AssignmentSyntax), "Assignment")]
[JsonDerivedType(typeof(BranchSyntax), "Branch")]
[JsonDerivedType(typeof(WhileSyntax), "While")]
[JsonDerivedType(typeof(RepeatSyntax), "Repeat")]
[JsonDerivedType(typeof(TransferSyntax), "Transfer")]
[JsonDerivedType(typeof(LoopSyntax), "Loop")]
[JsonDerivedType(typeof(LoopExitSyntax), "LoopExit")]
[JsonDerivedType(typeof(CallStatementSyntax), "CallStatement")]
[JsonDerivedType(typeof(LetSyntax), "Let")]
[JsonDerivedType(typeof(RegionSyntax), "Region")]
[JsonDerivedType(typeof(IfSyntax), "If")]
public abstract record StatementSyntax(SyntaxToken Name, TextSpan Span) : SyntaxNode(Span);
// Ordinary Give blocks share a single recursive grammar. The opening token
// anchors a lexical scope. In an else-if the implicit block starts at the if.
public sealed record BlockSyntax(SyntaxToken Name, ImmutableArray<StatementSyntax> Statements, TextSpan Span)
    : StatementSyntax(Name, Span);
public sealed record AssignmentSyntax(SyntaxToken Name, ExpressionSyntax Expression, TextSpan Span)
    : StatementSyntax(Name, Span);
public sealed record BranchSyntax(SyntaxToken Name, ConditionSyntax Condition, BlockSyntax Then, BlockSyntax? Else,
    TextSpan Span) : StatementSyntax(Name, Span);
public sealed record WhileSyntax(SyntaxToken Name, ConditionSyntax Condition, BlockSyntax Body, TextSpan Span)
    : StatementSyntax(Name, Span);
public sealed record RepeatSyntax(SyntaxToken Name, SyntaxToken Keyword, SyntaxToken? TestName, SyntaxToken? IncrementName,
    ExpressionSyntax Source, BlockSyntax Body, TextSpan Span) : StatementSyntax(Name, Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? DeclaredType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionSyntax? Initial { get; init; }
}
public enum Transfer { Return, Break, Continue }
public sealed record TransferSyntax(SyntaxToken Name, Transfer Kind, ExpressionSyntax? Value, TextSpan Span)
    : StatementSyntax(Name, Span);
public sealed record LoopSyntax(SyntaxToken Name, SyntaxToken Keyword, SyntaxToken? TestName, SyntaxToken? IncrementName,
    ExpressionSyntax Source, int BodyStart, ImmutableArray<StatementSyntax> Body, SyntaxToken Target, ExpressionSyntax Update,
    TextSpan Span) : StatementSyntax(Name, Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? DeclaredType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionSyntax? Initial { get; init; }
}
public sealed record LoopExitSyntax(SyntaxToken Name, ConditionSyntax Condition, TextSpan Span) : StatementSyntax(Name, Span);
public sealed record CallStatementSyntax(SyntaxToken Name, ExpressionSyntax Expression, TextSpan Span) : StatementSyntax(Name, Span);
public sealed record LetSyntax(SyntaxToken Name, ExpressionSyntax Expression, TextSpan Span) : StatementSyntax(Name, Span)
{
    // Keep the legacy constructor, deconstruction and JSON shape for inferred bindings.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? DeclaredType { get; init; }
}
public sealed record RegionSyntax(SyntaxToken Name, SyntaxToken Keyword, ImmutableArray<StatementSyntax> Body,
    TextSpan Span) : StatementSyntax(Name, Span);
public sealed record IfSyntax(SyntaxToken Name, ArgumentSyntax Condition, ImmutableArray<StatementSyntax> Body,
    ImmutableArray<StatementSyntax>? Else, TextSpan Span) : StatementSyntax(Name, Span);
[JsonDerivedType(typeof(LambdaSyntax), "Lambda")]
[JsonDerivedType(typeof(ConditionalExpressionSyntax), "Conditional")]
[JsonDerivedType(typeof(SwitchExpressionSyntax), "Switch")]
[JsonDerivedType(typeof(TextLiteralSyntax), "TextLiteral")]
[JsonDerivedType(typeof(TemplateSyntax), "Template")]
[JsonDerivedType(typeof(InterpolationSyntax), "Interpolation")]
[JsonDerivedType(typeof(IntegerSyntax), "Integer")]
[JsonDerivedType(typeof(FieldExpressionSyntax), "FieldAccess")]
[JsonDerivedType(typeof(IndexExpressionSyntax), "IndexAccess")]
[JsonDerivedType(typeof(InvocationSyntax), "Invocation")]
[JsonDerivedType(typeof(TypeTestExpressionSyntax), "TypeTest")]
[JsonDerivedType(typeof(UnaryExpressionSyntax), "Unary")]
[JsonDerivedType(typeof(BinaryExpressionSyntax), "Binary")]
[JsonDerivedType(typeof(ReferenceExpressionSyntax), "Reference")]
[JsonDerivedType(typeof(ParenthesizedExpressionSyntax), "Parenthesized")]
public abstract record ExpressionSyntax(TextSpan Span) : SyntaxNode(Span);
/// <summary>A nonescaping local callable. Parameters are explicit and the body supplies the result type.</summary>
public sealed record LambdaSyntax(ImmutableArray<SyntaxToken> ParameterTypes,
    ImmutableArray<SyntaxToken> Parameters, TextSpan Arrow, ExpressionSyntax? Expression, BlockSyntax? Block,
    TextSpan Span) : ExpressionSyntax(Span)
{
    [JsonIgnore] public SyntaxNode Body => (SyntaxNode?)Expression ?? Block!;
}
/// <summary>One selected value from if (predicate) { value } else { value }. Both arms are type checked.</summary>
public sealed record ConditionalExpressionSyntax(ConditionSyntax Condition, ExpressionSyntax Then,
    ExpressionSyntax Else, TextSpan Span) : ExpressionSyntax(Span);
public sealed record SwitchExpressionSyntax(ExpressionSyntax Subject, SyntaxToken Keyword,
    ImmutableArray<SwitchArmSyntax> Arms, TextSpan Span) : ExpressionSyntax(Span);
public sealed record SwitchArmSyntax(SyntaxToken Case, ImmutableArray<SyntaxToken> Bindings,
    ExpressionSyntax Value, TextSpan Span) : SyntaxNode(Span);
/// <summary>Test a value against a shape or interface. The target is a type name.</summary>
public sealed record TypeTestExpressionSyntax(ExpressionSyntax Operand, SyntaxToken Operator, SyntaxToken Target,
    TextSpan Span) : ExpressionSyntax(Span);
public sealed record UnaryExpressionSyntax(SyntaxToken Operator, ExpressionSyntax Operand, TextSpan Span) : ExpressionSyntax(Span);
public sealed record BinaryExpressionSyntax(ExpressionSyntax Left, SyntaxToken Operator, ExpressionSyntax Right,
    TextSpan Span) : ExpressionSyntax(Span)
{
    // The second token of a compound assignment or postfix statement.
    [JsonIgnore] public SyntaxToken? UpdateSuffix { get; internal init; }
}
public sealed record FieldExpressionSyntax(ExpressionSyntax Receiver, SyntaxToken Field, TextSpan Span) : ExpressionSyntax(Span);
/// <summary>Each endpoint is a complete expression. Only a leading caret measures from the end.</summary>
public sealed record IndexEndpointSyntax(SyntaxToken? FromEnd, ExpressionSyntax Distance, TextSpan Span) : SyntaxNode(Span);
public sealed record IndexExpressionSyntax(ExpressionSyntax Receiver, SyntaxToken Open, IndexEndpointSyntax? Start,
    SyntaxToken? Range, IndexEndpointSyntax? End, SyntaxToken Close, TextSpan Span) : ExpressionSyntax(Span)
{
    // A local indexed assignment reads one receiver and returns its updated value.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionSyntax? Replacement { get; init; }
}
public sealed record ReferenceExpressionSyntax(ReferenceSyntax Reference, TextSpan Span) : ExpressionSyntax(Span);
public sealed record ParenthesizedExpressionSyntax(ExpressionSyntax Expression, TextSpan Span) : ExpressionSyntax(Span);
public sealed record TextLiteralSyntax(SyntaxToken Token, TextSpan Span) : ExpressionSyntax(Span);
public sealed record TemplateSyntax(SyntaxToken Start, ImmutableArray<ExpressionSyntax> Parts, SyntaxToken End,
    TextSpan Span) : ExpressionSyntax(Span);
public sealed record InterpolationSyntax(ExpressionSyntax Value, TextSpan Span) : ExpressionSyntax(Span);
public sealed record IntegerSyntax(SyntaxToken? Minus, SyntaxToken Number, TextSpan Span) : ExpressionSyntax(Span);
public sealed record InvocationSyntax(bool IsCall, SyntaxToken Name, ImmutableArray<ArgumentSyntax> Arguments,
    TextSpan Span) : ExpressionSyntax(Span)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MutParameter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? MutKeyword { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyntaxToken? TypeArgument { get; init; }
    // Binding copies retain the original nominal name through private relocation.
    internal string? InferredArgument { get; init; }
    public bool IsMember { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromEnd { get; init; }
}

/// <summary>Tokens retain every original character. Recovery insertions are zero-width.</summary>
public sealed record ParseResult(CompilationUnitSyntax Root, ImmutableArray<SyntaxToken> MissingTokens,
    ImmutableArray<Diagnostic> Diagnostics);
public sealed record BindResult(Source? Source, ImmutableDictionary<string, TextSpan> Locations,
    ImmutableArray<Diagnostic> Diagnostics);
