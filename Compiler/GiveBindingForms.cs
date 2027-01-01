// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // The profile and the binder must see the same tail position. Keep the
    // original group and all of its tokens on the document's syntax tree.
    internal static bool HasBoundedReturn(FunctionSyntax function) => BoundedTailCall(ReturnForm(function));

    private static FunctionSyntax ReturnForm(FunctionSyntax function) =>
        function.Body.IsEmpty && function.ReturnExpression is ParenthesizedExpressionSyntax group &&
        Peel(group) is ConditionalExpressionSyntax choice
            ? function with { ReturnExpression = choice with { Span = group.Span } } : function;

    // These operands designate a declaration or the identity of an existing
    // read. Grouping a name changes neither. No expression becomes a writable
    // argument, an escaping callback or a new declaration through this step.
    private static int FirstNamedOperand(InvocationSyntax call)
    {
        if (call.IsMember || call.IsCall || call.TypeArgument != null || call.MutKeyword != null) return -1;
        string name = call.Name.Text;
        int count = call.Arguments.Length;
        if (count == 1 && name is "Length" or "Count") return 0;
        if (count == 3 && name is "Fold" or "FoldBytes") return 2;
        if (count == 3 && name == "Resolve") return 1;
        return Builtins.TryGetValue(name, out var op) && op.Arity == count && op.Last != Operand.Values
            ? count - 1 : -1;
    }

    private static InvocationSyntax NamedOperands(InvocationSyntax call)
    {
        int first = FirstNamedOperand(call);
        if (first < 0) return call;
        ImmutableArray<ArgumentSyntax>.Builder? args = null;
        for (int i = first; i < call.Arguments.Length; i++)
            if (call.Arguments[i] is ComputedArgumentSyntax { Expression: ParenthesizedExpressionSyntax group } &&
                Peel(group) is ReferenceExpressionSyntax reference)
                (args ??= call.Arguments.ToBuilder())[i] = reference.Reference;
        return args == null ? call : call with { Arguments = args.ToImmutable() };
    }

    internal static CompilationUnitSyntax BindingForms(CompilationUnitSyntax root)
    {
        CallInference? visitor = null;
        FunctionSyntax Prepare(FunctionSyntax f)
        {
            var candidate = ReturnForm(f);
            if (!ReferenceEquals(candidate, f) && BoundedTailCall(candidate)) f = candidate;
            if (!f.DescendantNodes().OfType<InvocationSyntax>().Any(c => FirstNamedOperand(c) >= 0 &&
                c.Arguments.Any(a => a is ComputedArgumentSyntax { Expression: ParenthesizedExpressionSyntax }))) return f;
            return (visitor ??= new(null)).ProjectNames(f);
        }

        static ImmutableArray<T> Map<T>(ImmutableArray<T> source, Func<T, T> visit) where T : class
        {
            ImmutableArray<T>.Builder? changes = null;
            for (int i = 0; i < source.Length; i++)
            {
                var updated = visit(source[i]);
                if (!ReferenceEquals(updated, source[i])) (changes ??= source.ToBuilder())[i] = updated;
            }
            return changes?.ToImmutable() ?? source;
        }

        var functions = Map(root.Functions, Prepare);
        var types = Map(root.Types, type =>
        {
            var members = Map(type.Members, Prepare);
            var methods = Map(type.Methods, method =>
            {
                var signature = Prepare(method.Signature);
                return ReferenceEquals(signature, method.Signature) ? method : method with { Signature = signature };
            });
            return members == type.Members && methods == type.Methods ? type :
                type with { Members = members, Methods = methods };
        });
        return functions == root.Functions && types == root.Types ? root : root with { Functions = functions, Types = types };
    }
}
