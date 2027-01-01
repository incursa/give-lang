// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private SyntaxToken LexicalType(SyntaxToken token, FunctionSyntax owner) =>
            closedRecords.TryGetValue(token.Text, out var product) ? token with { Text = product } :
            owner.StringAlias && token.Text == "string" ? token with { Text = "text" } :
            GiveTypeNames.Protect(token, owner.PrimitiveAliases);

        // Bind the initializer exactly once, in the preceding scope. After
        // conversion, ordinary local assignment, capture and join rules apply.
        private Value InitializeLocal(LetSyntax binding, SyntaxToken annotation, Value value,
            FunctionSyntax owner, Context scope, EmitValue emit, Func<Value, string, TextSpan, Context, Value> project)
        {
            var type = LexicalType(annotation, owner);
            if (owner.LocalPorts?.TryGetValue(annotation.Span.Start, out var closed) == true) type = closed;
            if (TypeOf(type) is not { } expected || value.Kind is not { } actual) return value;
            var span = binding.Expression.Span;
            value = ConvertPrimitive(value, expected, span, scope, emit);
            if (expected == TextKind.Record && actual == expected)
                return project(value, type.Text, span, scope);
            if (value.Kind != expected)
            {
                string hint = RetainHint(expected, actual);
                if (Word(actual) && Word(expected) && Integral.Castable(Name(actual), Name(expected)))
                    hint = value.Constant is { } n && value.Upper == null
                        ? $" The constant {n} does not fit {Name(expected)}."
                        : $" Use an explicit checked ({Name(expected)}) conversion if the value fits.";
                Error("MS5109", span, $"Initializer for '{binding.Name.Text}' expects {DescribeType(expected, type.Text)}, " +
                    $"got {DescribeType(actual, value.Product)}." + hint);
            }
            return value;
        }
    }
}
