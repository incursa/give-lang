// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // A writable place belongs to the caller. A helper consumes a snapshot
        // and produces its replacement. Keep the marker on both sides until
        // overload and receiver resolution have selected a concrete target.
        private CompilationUnitSyntax UpdateBodies(CompilationUnitSyntax root)
        {
            if (!root.UsesUpdates) return root;
            if (!unified || OriginalLayout)
            {
                Error("GV2093", root.Span, "Writable arguments require current Give lowering.");
                return root;
            }
            // Marked invocations are never values. Require the exact caller
            // token to be the assignment target, including compact loop syntax.
            // A marker on an outer call gives no permission to its arguments.
            var statements = new HashSet<InvocationSyntax>(ReferenceEqualityComparer.Instance);
            foreach (var node in root.DescendantNodes())
                switch (node)
                {
                    case AssignmentSyntax assignment:
                        Register(assignment.Name, assignment.Expression);
                        break;
                    case LoopSyntax loop:
                        Register(loop.Target, loop.Update);
                        break;
                    case InvocationSyntax { MutKeyword: { } at } call when !statements.Remove(call):
                        Error("GV2093", at.Span, "A writable call must be a statement that replaces its own target.");
                        return root;
                    case OperationSyntax { Signature.MutKeyword: { } op }:
                        Error("GV2093", op.Span, "Only a concrete implementation can declare a writable argument.");
                        return root;
                }
            return root with
            {
                Functions = [.. root.Functions.Select(f => Lower(f, null))],
                Types = [.. root.Types.Select(type => type with
                {
                    Members = [.. type.Members.Select(f => Lower(f, type.Kind))]
                })]
            };

            void Register(SyntaxToken target, ExpressionSyntax expression)
            {
                if (expression is InvocationSyntax { MutParameter: int slot, TypeArgument: null } call &&
                    slot >= 0 && slot < call.Arguments.Length &&
                    call.Arguments[slot] is ReferenceSyntax { Port: null } actual &&
                    target.Span == actual.Name.Span && target.Text == actual.Name.Text)
                    statements.Add(call);
            }

            FunctionSyntax Lower(FunctionSyntax fn, DeclarationKind? owner)
            {
                if (fn.MutParameter is not { } index) return fn;
                var at = fn.MutKeyword?.Span ?? fn.Name.Span;
                if (owner is not (null or DeclarationKind.Record) || fn.Name.Text == "main" ||
                    fn.TypeParameter != null || fn.ClosedType != null || fn.OperatorToken != null ||
                    fn.ConstantKeyword != null || fn.SerialKeyword != null || fn.Requires != null || fn.Ensures != null ||
                    fn.ReturnType?.Text != "void" || fn.Body is not [BlockSyntax block] ||
                    index < 0 || index >= fn.Parameters.Length || fn.Parameters.Length != fn.ParameterTypes.Length)
                {
                    Error("GV2093", at, "Use mut on a void helper or a concrete record operation with one writable argument.");
                    return fn;
                }
                if (block.LocalNodes().OfType<TransferSyntax>().FirstOrDefault(t => t.Kind == Transfer.Return) is { } exit)
                {
                    Error("GV2093", exit.Span, "A mut helper returns its updated argument implicitly. Omit return.");
                    return fn;
                }

                var name = fn.Parameters[index];
                var result = new ReferenceExpressionSyntax(new ReferenceSyntax(name, null, name.Span), name.Span);
                var finish = new TransferSyntax(name, Transfer.Return, result, name.Span);
                return fn with
                {
                    ReturnType = fn.ParameterTypes[index],
                    Body = [block with { Statements = [.. block.Statements, finish] }]
                };
            }
        }

        private void CheckUpdateType(Definition helper)
        {
            if (helper.Syntax.MutParameter is not { } index) return;
            var type = helper.Syntax.ParameterTypes[index];
            if (!OwnedScalar(helper.Result) && !(helper.Result == TextKind.Record &&
                layouts.ContainsKey(type.Text) && records[type.Text].Kind == DeclarationKind.Record))
                Error("GV2093", type.Span, "A writable argument needs an owned scalar, an array or a concrete record.");
        }
    }
}
