// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class GiveSyntax
{
    /// <summary>
    /// Rewrite the expressions in a detached document in source child order, children first.
    /// Each use of a shared child is visited separately. Return the input to keep it.
    /// Replacement children are not revisited during the same rewrite.
    /// </summary>
    public static Document RewriteExpressions(this Document document, Func<Expression, Expression> rewrite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(rewrite);
        cancellationToken.ThrowIfCancellationRequested();
        if (document.Declarations.IsDefaultOrEmpty) throw new ArgumentException("Expected a Give declaration.");
        var declarations = Map(document.Declarations, VisitDeclaration);
        return declarations == document.Declarations ? document : document with { Declarations = declarations };

        Declaration VisitDeclaration(Declaration declaration)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (declaration is Function function) return VisitFunction(function);
            if (declaration is not Record record) throw new ArgumentException("Expected a record or function.");
            if (record.Operations.IsDefaultOrEmpty) return record;
            var methods = Map(record.Operations, VisitFunction);
            return methods == record.Operations ? record : record with { Operations = methods };
        }

        Function VisitFunction(Function function)
        {
            ArgumentNullException.ThrowIfNull(function);
            var result = RewriteResult(function.Result, rewrite, cancellationToken);
            return ReferenceEquals(result, function.Result) ? function : function with { Result = result };
        }
    }

    private static ImmutableArray<T> Map<T>(ImmutableArray<T> source, Func<T, T> transform) where T : class
    {
        ImmutableArray<T>.Builder? changed = null;
        for (int i = 0; i < source.Length; i++)
        {
            var value = transform(source[i]);
            if (!ReferenceEquals(value, source[i])) (changed ??= source.ToBuilder())[i] = value;
        }
        return changed == null ? source : changed.MoveToImmutable();
    }

    private static Expression RewriteResult(Expression result, Func<Expression, Expression> rewrite,
        CancellationToken cancellationToken)
    {
        var work = new Stack<(Expression Node, bool Rebuild)>();
        var values = new Stack<Expression>();
        work.Push((result, false));
        while (work.TryPop(out var step))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = step.Node;
            if (!step.Rebuild)
            {
                work.Push((node, true));
                switch (node)
                {
                    case Name or Number or Text: break;
                    case Group group: work.Push((group.Value, false)); break;
                    case Unary unary: work.Push((unary.Operand, false)); break;
                    case Field field: work.Push((field.Receiver, false)); break;
                    case Binary binary:
                        work.Push((binary.Right, false));
                        work.Push((binary.Left, false));
                        break;
                    case Element element:
                        work.Push((element.Index, false));
                        work.Push((element.Receiver, false));
                        break;
                    case Call call when !call.Arguments.IsDefault:
                        for (int i = call.Arguments.Length - 1; i >= 0; i--) work.Push((call.Arguments[i], false));
                        if (call.Receiver != null) work.Push((call.Receiver, false));
                        break;
                    default: throw new ArgumentException("Expected a Give expression.");
                }
                continue;
            }

            // Compare identities, not record equality. A replacement can be structurally
            // equal to its input, and comparing deep record chains would recurse.
            Expression current = node;
            switch (node)
            {
                case Group group:
                    var inner = values.Pop();
                    if (!ReferenceEquals(inner, group.Value)) current = group with { Value = inner };
                    break;
                case Unary unary:
                    var operand = values.Pop();
                    if (!ReferenceEquals(operand, unary.Operand)) current = unary with { Operand = operand };
                    break;
                case Field field:
                    var owner = values.Pop();
                    if (!ReferenceEquals(owner, field.Receiver)) current = field with { Receiver = owner };
                    break;
                case Binary binary:
                    var right = values.Pop();
                    var left = values.Pop();
                    if (!ReferenceEquals(left, binary.Left) || !ReferenceEquals(right, binary.Right))
                        current = binary with { Left = left, Right = right };
                    break;
                case Element element:
                    var index = values.Pop();
                    var collection = values.Pop();
                    if (!ReferenceEquals(collection, element.Receiver) || !ReferenceEquals(index, element.Index))
                        current = element with { Receiver = collection, Index = index };
                    break;
                case Call call:
                    ImmutableArray<Expression>.Builder? args = null;
                    for (int i = call.Arguments.Length - 1; i >= 0; i--)
                    {
                        var arg = values.Pop();
                        if (!ReferenceEquals(arg, call.Arguments[i])) (args ??= call.Arguments.ToBuilder())[i] = arg;
                    }
                    var receiver = call.Receiver == null ? null : values.Pop();
                    if (args != null || !ReferenceEquals(receiver, call.Receiver))
                        current = call with { Receiver = receiver, Arguments = args?.MoveToImmutable() ?? call.Arguments };
                    break;
            }
            values.Push(rewrite(current) ?? throw new ArgumentException("A rewrite must return an expression.", nameof(rewrite)));
        }
        return values.Pop();
    }
}
