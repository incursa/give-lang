// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>
/// Direct literal or template at a resolved string parameter. ParameterIndex
/// counts formal parameters, including an implicit receiver, starting at zero.
/// HoleTypes follow the interpolation sites in source order before formatting.
/// </summary>
public sealed record GiveTextArgument(string Function, int ParameterIndex, ImmutableArray<string> HoleTypes);

internal sealed record GiveSourceInfo(ImmutableDictionary<TextSpan, GiveOperator> Operators,
    ImmutableDictionary<TextSpan, string> Locals, ImmutableDictionary<TextSpan, GiveTextArgument> Text)
{
    internal ImmutableDictionary<TextSpan, GiveCallInfo> Calls { get; init; } = ImmutableDictionary<TextSpan, GiveCallInfo>.Empty;
    internal ImmutableDictionary<TextSpan, string> InferredArguments { get; init; } = ImmutableDictionary<TextSpan, string>.Empty;
    internal ImmutableDictionary<TextSpan, string> Values { get; init; } = ImmutableDictionary<TextSpan, string>.Empty;
    internal ImmutableDictionary<TextSpan, string> OperationContracts { get; init; } = ImmutableDictionary<TextSpan, string>.Empty;
    internal ImmutableDictionary<TextSpan, string> IndexTypes { get; init; } = ImmutableDictionary<TextSpan, string>.Empty;
    internal ImmutableDictionary<TextSpan, GiveConstantInfo> Constants { get; init; } = ImmutableDictionary<TextSpan, GiveConstantInfo>.Empty;
    internal static readonly GiveSourceInfo Empty = new(ImmutableDictionary<TextSpan, GiveOperator>.Empty,
        ImmutableDictionary<TextSpan, string>.Empty, ImmutableDictionary<TextSpan, GiveTextArgument>.Empty);
}

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private Dictionary<TextSpan, string>? inferredArguments;
        private Dictionary<TextSpan, string>? holeTypes;
        private Dictionary<TextSpan, GiveTextArgument>? textArguments;

        private ImmutableDictionary<TextSpan, string>.Builder? localTypes;

        private void NoteLocal(SyntaxToken name, TextKind kind, string? product = null)
        {
            if (unified) (localTypes ??= ImmutableDictionary.CreateBuilder<TextSpan, string>())[name.Span] =
                product is null ? Name(kind) : DisplayRecord(product);
        }

        private Dictionary<TextSpan, string>? operationContracts;

        private void NoteOperation(SyntaxToken token, string name, Definition helper)
        {
            // A Self instance has a concrete signature. Its declaration is
            // the operation on the original contract, even through a child.
            var signature = dispatch.TryGetValue(name, out var method) ? method.Entry.Syntax : helper.Syntax;
            if (signature.ParameterTypes.IsEmpty ||
                !records.TryGetValue(signature.ParameterTypes[0].Text, out var type) ||
                type.Kind is not (DeclarationKind.Interface or DeclarationKind.Shape)) return;
            (operationContracts ??= [])[token.Span] = type.Name.Text;
            if (helper.Result is { } kind)
                NoteLocal(token, kind, kind == TextKind.Record ? helper.Syntax.ReturnType!.Text : null);
        }

        private Dictionary<TextSpan, string>? indexTypes;

        private void RecordIndex(IndexExpressionSyntax index, string kind)
        {
            (indexTypes ??= [])[index.Open.Span] = kind;
            if (index.Start?.FromEnd is { } first) indexTypes[first.Span] = kind;
            if (index.End?.FromEnd is { } last) indexTypes[last.Span] = kind;
        }

        public GiveSourceInfo SourceInfo() => new(ResolvedOperators(), LocalResults(),
            textArguments?.ToImmutableDictionary() ?? ImmutableDictionary<TextSpan, GiveTextArgument>.Empty)
            {
                Calls = ResolvedCalls(),
                Constants = constantInfo?.ToImmutableDictionary() ?? ImmutableDictionary<TextSpan, GiveConstantInfo>.Empty,
                InferredArguments = inferredArguments?.ToImmutableDictionary() ?? ImmutableDictionary<TextSpan, string>.Empty,
                Values = localTypes?.ToImmutable() ?? ImmutableDictionary<TextSpan, string>.Empty,
                OperationContracts = operationContracts?.ToImmutableDictionary() ?? ImmutableDictionary<TextSpan, string>.Empty,
                IndexTypes = indexTypes?.ToImmutableDictionary() ?? ImmutableDictionary<TextSpan, string>.Empty
            };

        private void RecordTextArgument(Definition helper, int index, ArgumentSyntax argument)
        {
            if (helper.IsLambda || argument is not ComputedArgumentSyntax actual) return;
            var value = actual.Expression;
            while (value is ParenthesizedExpressionSyntax group) value = group.Expression;
            if (value is not (TextLiteralSyntax or TemplateSyntax)) return;
            var types = ImmutableArray.CreateBuilder<string>();
            if (value is TemplateSyntax template)
                foreach (var part in template.Parts)
                    if (part is InterpolationSyntax hole)
                    {
                        if (holeTypes == null || !holeTypes.TryGetValue(hole.Span, out var type)) return;
                        types.Add(type);
                    }
            (textArguments ??= [])[value.Span] = new(helper.Syntax.Name.Text, index, types.DrainToImmutable());
        }

        private void RecordHole(InterpolationSyntax hole, TextKind? type)
        {
            if (type is { } kind && (kind is TextKind.Bool or TextKind.Int or TextKind.Long or TextKind.Text || Extended(kind)))
                (holeTypes ??= [])[hole.Span] = Name(kind);
        }
    }
}
