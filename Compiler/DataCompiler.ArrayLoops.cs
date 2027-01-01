// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Only closed, successfully checked layouts may be traversed here.
        // Options, recovery results and structural views have different demand
        // rules and are excluded even when their displayed fields look similar.
        private bool RecordState(Value value) =>
            unified && recordLayoutsVerified && value is { Kind: TextKind.Record, Product: { } name } &&
            layouts.ContainsKey(name) && records[name].Kind == DeclarationKind.Record;

        private sealed partial class Blocks
        {
            // The parser projects a simple final assignment onto LoopSyntax.
            // Restore that statement and any early exits for the block binder.
            internal void RecordLoop(LoopSyntax loop, Context scope)
            {
                StatementSyntax RestoreExit(StatementSyntax statement) =>
                    statement is LoopExitSyntax exit
                        ? new BranchSyntax(exit.Name, exit.Condition,
                            new(exit.Name, [new TransferSyntax(exit.Name,
                                exit.Name.Text == "break" ? Transfer.Break : Transfer.Continue, null, exit.Span)], exit.Span),
                            null, exit.Span)
                        : statement;
                var body = new BlockSyntax(loop.Keyword, [.. loop.Body.Select(RestoreExit),
                    new AssignmentSyntax(loop.Target, loop.Update, loop.Update.Span)], loop.Span);
                Loop(new(loop.Name, loop.Keyword, loop.TestName, loop.IncrementName, loop.Source, body, loop.Span)
                    { DeclaredType = loop.DeclaredType, Initial = loop.Initial }, scope);
            }

            // Project a source product to owned cells, preserving its original
            // construction gates. Reassembly never invokes a source constructor.
            private void ProjectLeaves(Value value, TextSpan span, Context scope, Action<Value> leaf)
            {
                if (value.Product is not { } name)
                {
                    leaf(value);
                    return;
                }
                foreach (var field in owner.boundFields[name])
                    ProjectLeaves(field.Project(value, span, scope, emit), span, scope, leaf);
                if (owner.lengthRows.Contains(name))
                    leaf(emit("RecordReady", TextKind.Int, [value.Slot], span, scope));
            }

            // Use the same lazy reassembly for local and return cells. A
            // single-column accumulator has no surrounding BlockState.
            private Value Restore(Value state, bool packed, int start, TextKind kind, string? name,
                TextSpan span, Context scope)
            {
                int index = start;
                return Assemble(kind, name);

                Value Assemble(TextKind type, string? record)
                {
                    if (record == null) return packed ? Field(state, index++, type, span, scope) : state;
                    int[] parts = [.. owner.boundFields[record].Select(f => Assemble(f.Kind!.Value, f.Product).Slot)];
                    var construction = scope;
                    if (owner.lengthRows.Contains(record))
                    {
                        int gate = function.Steps.Count;
                        Field(state, index++, TextKind.Int, span, scope);
                        construction = scope with { Start = gate, End = gate + 1 };
                    }
                    return emit("Record", TextKind.Record, parts, span, construction, resource: record) with { Product = record };
                }
            }
        }
    }
}
