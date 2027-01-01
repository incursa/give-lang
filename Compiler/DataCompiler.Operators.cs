// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>One exact static choice for an arithmetic token in a bound source.</summary>
public sealed record GiveOperator(string Owner, string Left, string Right, string Result, string Symbol)
{
    public string Signature => $"{Result} {Owner}.operator {Symbol}({Left}, {Right})";
}

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private readonly Dictionary<(TokenKind Kind, string Left, string Right), (GiveOperator Contract, Definition Body)>
            arithmetic = [];
        private readonly Dictionary<TextSpan, GiveOperator> choices = [];
        private readonly HashSet<Definition> arithmeticBodies = [];
        public ImmutableDictionary<TextSpan, GiveOperator> ResolvedOperators() => choices.ToImmutableDictionary();

        // The trial has one exact payload per concrete arithmetic value. This
        // keeps demand stable across providers without choosing a field by
        // spelling, invoking a conversion, or demanding the enclosing product.
        private bool IsQuantity(string name) =>
            records.TryGetValue(name, out var type) && type is
                { Kind: DeclarationKind.Record, Fields: [{ Type.Text: "int" or "long" }] };

        private void RegisterOperator(string owner, Definition body, SyntaxToken token)
        {
            var fn = body.Syntax;
            if (fn.ReturnType?.Text != owner || fn.ParameterTypes is not [var lhs, var rhs] ||
                !IsQuantity(lhs.Text) || (token.Kind == TokenKind.Plus ? !IsQuantity(rhs.Text) : rhs.Text != "int") ||
                lhs.Text != owner && rhs.Text != owner)
            {
                Error("GV2051", token.Span, "Expected a checked sum of two integer-backed records or division of one by int. " +
                    "The containing record must supply an operand and the result. Each record must have exactly one int or long field.");
                return;
            }
            var contract = new GiveOperator(owner, lhs.Text, rhs.Text, owner, token.Text);
            if (!arithmetic.TryAdd((token.Kind, lhs.Text, rhs.Text), (contract, body)))
                Error("GV2052", token.Span, $"Ambiguous operator '{token.Text}' for ({lhs.Text}, {rhs.Text}). Declare it on only one type.");
            arithmeticBodies.Add(body);
            contractHelpers.Add(body);
            // Imported signatures use the declaring file's coordinates. The
            // caller's map includes local tokens only, even at equal offsets.
            if (!body.Visited) choices[token.Span] = contract;
            if (replay)
                Error("GV2053", token.Span, "Explicit arithmetic operators require current lowering. Remove --rebuild-original.");
        }

        private Context OperandGate(Definition body, EmitValue emit)
        {
            // Both observations have the same entering scope. Neither waits
            // for the other. The usual entry/final gates include both even
            // for a provider that just forwards a parameter.
            for (int i = 0; i < 2; i++)
            {
                var name = body.Syntax.ParameterTypes[i].Text;
                var where = body.Syntax.Parameters[i].Span;
                if (name == "int") emit("Copy", TextKind.Int, [i], where, default);
                else emit("Field", TypeOf(records[name].Fields[0].Type), [i], where, default, literal: 0);
            }
            return new(0, body.Steps.Count);
        }

        private bool TryArithmetic(BinaryExpressionSyntax expression, Value left, Value right, Context scope,
            EmitValue emit, out Value result)
        {
            result = default;
            var op = expression.Operator;
            if (op.Kind is not (TokenKind.Plus or TokenKind.Slash) || arithmetic.Count == 0 ||
                left.Product == null && right.Product == null || left.Kind == null || right.Kind == null) return false;
            string lhs = left.Product ?? Name(left.Kind.Value), rhs = right.Product ?? Name(right.Kind.Value);
            if (!arithmetic.TryGetValue((op.Kind, lhs, rhs), out var target))
            {
                if (!Declares(left.Product) && !Declares(right.Product)) return false;
                Error("MS5108", op.Span, $"No checked operator '{op.Text}' for ({lhs}, {rhs}). " +
                    "Match both operand types in the declared order.");
                return true;
            }
            choices[op.Span] = target.Contract;
            var fn = target.Body;
            result = emit(fn.Syntax.Name.Text, fn.Result, [left.Slot, right.Slot], expression.Span, scope, fn)
                with { Product = target.Contract.Result };
            return true;

            bool Declares(string? name) => name != null && records.TryGetValue(name, out var owner) &&
                owner.Members.Any(member => member.OperatorToken?.Kind == op.Kind);
        }
    }
}
