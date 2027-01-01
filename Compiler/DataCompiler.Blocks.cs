// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private delegate Value BindCondition(ConditionSyntax condition, ref Context scope);

        // A binding denotes one producer. A write changes the environment,
        // never a previously captured producer. A block exports only new
        // versions of incoming names and its possible control destinations.
        private sealed partial class Blocks(Analysis owner, Definition function,
            Dictionary<string, Value> values, HashSet<string> declared, Dictionary<string, BoundLambda> localFunctions,
            Func<ExpressionSyntax, Context, bool, Value> expression, BindCondition predicate,
            Func<ImmutableArray<StatementSyntax>, bool, Context, Context> bind,
            Func<ReferenceSyntax?, ExpressionSyntax?, Context, Value> result,
            Func<Value, TextKind?, TextSpan, Context, Value> convert,
            Func<Value, string, TextSpan, Context, Value> project, EmitValue emit)
        {
            [Flags]
            private enum Paths { Next = 1, Continue = 2, Break = 4, Return = 8 }

            private readonly record struct Flow(Paths Paths, Value? Signal = null, Value? Result = null)
            {
                internal bool FallsThrough => (Paths & Paths.Next) != 0;
                internal bool Mixed => FallsThrough && Paths != Paths.Next;
            }

            private static readonly Flow Next = new(Paths.Next);
            private readonly HashSet<string> readOnly = function.Syntax.Parameters
                .Where((_, index) => index != function.Syntax.MutParameter).Select(p => p.Text).ToHashSet(StringComparer.Ordinal);

            internal int Function(BlockSyntax body, Context scope)
            {
                var flow = Sequence(body.Statements, scope, function.Syntax.SerialKeyword != null).Run();
                if (flow.Paths != Paths.Return || flow.Result == null)
                {
                    owner.Error("GV2040", new(Math.Max(body.Span.Start, body.Span.End - 1), 0),
                        "Every path through this function must return a value.");
                    return 0;
                }
                if (function.IsLambda) function.InferResult(flow.Result.Value);
                return flow.Result.Value.Slot;
            }

            private sealed record Pending(Dictionary<string, Value> Entry, Flow Exit, Context Context, TextSpan Span);

            // There is one copy of the suffix no matter how many branches can
            // reach it. A partial transfer adds a guard until the end of the
            // current sequence. Join it one lexical guard at a time so that
            // every data edge still satisfies the model's dominance checks.
            private async Traversal<Flow> Sequence(ImmutableArray<StatementSyntax> statements, Context scope, bool serial)
            {
                if (serial) scope = scope with { Required = true };
                Stack<Pending>? pending = null;
                Flow flow = Next;
                foreach (var (index, statement) in statements.Index())
                {
                    if (!flow.FallsThrough)
                    {
                        owner.Error("GV2041", statement.Name.Span, "This statement follows an unconditional transfer.");
                        break;
                    }
                    if (flow.Mixed)
                    {
                        // Each partial exit keeps a copy of all preceding guards.
                        // Limit transient quadratic storage separately from the
                        // serialized package until these snapshots share prefixes.
                        long depth = scope.Guards.AsSpan().Length;
                        const long guardSnapshotBytes = 32L << 20;
                        if (depth * (depth + 1) / 2 * sizeof(int) > guardSnapshotBytes)
                        {
                            owner.Error("MS5113", statement.Span,
                                "The continuation's guard snapshots exceed 32 MiB of compiler scratch space.");
                            break;
                        }
                        (pending ??= new()).Push(new(Snapshot(), flow, scope, statement.Span));
                        scope = scope.Under(-flow.Signal!.Value.Slot - 1);
                    }

                    int start = function.Steps.Count;
                    flow = await Statement(statement, scope, index + 1 < statements.Length);
                    if (serial && start != function.Steps.Count)
                        scope = scope with { Start = start, End = function.Steps.Count };
                }
                while (pending != null && pending.TryPop(out var split))
                {
                    var exit = split.Exit;
                    int test = exit.Signal!.Value.Slot;
                    MergeValues(test, split.Entry, values, split.Entry.Keys, split.Span, split.Context);
                    flow = Merge(test, exit with { Paths = exit.Paths & ~Paths.Next }, flow, split.Span, split.Context);
                }
                return flow;
            }

            private async Traversal<Flow> Statement(StatementSyntax statement, Context scope, bool hasSuffix)
            {
                switch (statement)
                {
                    case BlockSyntax block:
                        return await InScope(block, scope);
                    case BranchSyntax branch:
                        var test = predicate(branch.Condition, ref scope);
                        var before = Snapshot();
                        var yes = await InScope(branch.Then, scope.Under(test.Slot + 1));
                        var left = Snapshot();
                        values.Clear();
                        foreach (var (name, value) in before) values.Add(name, value);
                        var no = branch.Else == null ? Next : await InScope(branch.Else, scope.Under(-test.Slot - 1));
                        MergeValues(test.Slot, left, values, before.Keys, branch.Span, scope);
                        // When the suffix immediately supplies the other arm,
                        // its join can carry the view directly. A separate tag
                        // and padded selection would copy every selector twice.
                        if (hasSuffix && !scope.Required && !InLoop && !owner.OriginalLayout &&
                            yes.Paths == Paths.Return && no.Paths == Paths.Next &&
                            yes.Result is { Product: { } view } && !owner.slotsByContract.GetValueOrDefault(view).IsDefaultOrEmpty)
                            return new(Paths.Return | Paths.Next, test, yes.Result);
                        return Merge(test.Slot, yes, no, branch.Span, scope);
                    case AssignmentSyntax update:
                        Assign(update, scope);
                        return Next;
                    case TransferSyntax { Kind: Transfer.Return } give:
                        return new(Paths.Return, Result: result(null, give.Value, scope));
                    case TransferSyntax exit:
                        if (!InLoop)
                        {
                            owner.Error("GV2042", exit.Name.Span, $"'{exit.Name.Text}' needs an enclosing loop in this function.");
                            return Next;
                        }
                        return new(exit.Kind == Transfer.Break ? Paths.Break : Paths.Continue);
                    case WhileSyntax cursor:
                        return Cursor(cursor, scope);
                    case RepeatSyntax repeat:
                        return Loop(repeat, scope);
                    case RegionSyntax region:
                        // Historic scheduling regions share their surrounding
                        // declarations. Only actual lexical blocks pop names.
                        BindStatement(region with { Body = [] }, scope);
                        return await Sequence(region.Body, scope, region.Keyword.Kind == TokenKind.Serial);
                    default:
                        BindStatement(statement, scope);
                        return Next;
                }
            }

            private Dictionary<string, Value> Snapshot() => new(values, StringComparer.Ordinal);

            // A single ordinary binding introduces at most its own name. Keep
            // just those additions so deeply nested scopes need linear storage.
            // Assignments to existing producers survive the end of the scope.
            private readonly Stack<string> introduced = new();

            private void BindStatement(StatementSyntax statement, Context scope)
            {
                int count = declared.Count;
                bind([statement], false, scope);
                if (declared.Count > count) introduced.Push(statement.Name.Text);
            }

            // The separately bound loop step enters through this synchronous
            // boundary. All nested blocks resume on the same traversal.
            private Flow Scoped(BlockSyntax body, Context scope) => InScope(body, scope).Run();

            private async Traversal<Flow> InScope(BlockSyntax body, Context scope)
            {
                int mark = introduced.Count;
                var flow = await Sequence(body.Statements, scope, false);
                while (introduced.Count > mark)
                {
                    string name = introduced.Pop();
                    declared.Remove(name);
                    values.Remove(name);
                    localFunctions.Remove(name);
                }
                return flow;
            }

            private void Assign(AssignmentSyntax update, Context scope)
            {
                string name = update.Name.Text;
                int start = function.Steps.Count;
                var value = expression(update.Expression, scope, false);
                if (!values.TryGetValue(name, out var old) || readOnly.Contains(name))
                {
                    owner.Error("GV2043", update.Name.Span, $"'{name}' is not a writable local in this scope.");
                    return;
                }
                value = convert(value, old.Kind, update.Expression.Span, scope);
                if (old.Product is { } product) value = project(value, product, update.Expression.Span, scope);
                if (value.Kind == null || old.Kind == null) return;
                if (value.Kind != old.Kind || value.Product != old.Product)
                {
                    owner.Error("MS5109", update.Expression.Span,
                        $"Assignment to '{name}' expects {old.Product ?? Name(old.Kind.Value)}, got {value.Product ?? Name(value.Kind.Value)}.");
                    return;
                }
                if (scope.Required && start == function.Steps.Count)
                    value = emit("Copy", value.Kind, [value.Slot], update.Span, scope) with { Product = value.Product };
                values[name] = value.Bound;
            }

            private void MergeValues(int test, Dictionary<string, Value> yes, Dictionary<string, Value> no,
                IEnumerable<string> names, TextSpan span, Context scope)
            {
                foreach (string name in names)
                    if (yes[name] != no[name])
                        values[name] = Select(test, yes[name], no[name], span, scope);
            }

            private Value Select(int test, Value yes, Value no, TextSpan span, Context scope) =>
                emit("Select", yes.Kind, [test, yes.Slot, no.Slot], span, scope) with { Product = yes.Product };

            private Flow Merge(int test, Flow yes, Flow no, TextSpan span, Context scope)
            {
                var paths = yes.Paths | no.Paths;
                // The dynamic tag is needed only for genuinely different
                // destinations. Zero is the sole fallthrough tag.
                Value? tag = (paths & (paths - 1)) == 0 ? null :
                    Select(test, Tag(yes, span, scope), Tag(no, span, scope), span, scope);
                Value? returned = null;
                if ((paths & Paths.Return) != 0)
                {
                    if ((function.Step?.Destination ?? function).IsLambda &&
                        yes.Result is { } left && no.Result is { } right)
                    {
                        // The same guarded widening as an if expression.
                        // A return nested in a loop need not come last.
                        left = convert(left, right.Kind, span, scope.Under(test + 1));
                        right = convert(right, left.Kind, span, scope.Under(-test - 1));
                        if (left.Product != right.Product || left.Kind != right.Kind)
                            owner.Error("MS5109", span, "A local function must return compatible values on every path.");
                        return new(paths, tag, Select(test, left, right, span, scope));
                    }
                    var zero = yes.Result != null && no.Result != null ? default :
                        Unused(yes.Result ?? no.Result ?? default, span);
                    returned = Select(test, yes.Result ?? zero, no.Result ?? zero, span, scope);
                }
                return new(paths, tag, returned);
            }

            private Value Tag(Flow flow, TextSpan span, Context scope) => flow.Signal ??
                emit("Const", TextKind.Int, [], span, scope, literal: flow.Paths switch
                {
                    Paths.Next => 0, Paths.Continue => 1, Paths.Break => 2, Paths.Return => 3,
                    _ => throw new InvalidOperationException("Missing block destination.")
                });

            // An exit payload has meaning only on a returning path. Close a
            // one-sided payload at its guard with a typed, unreachable input.
            // Never use a user initializer or invoke a constructor for padding.
            private readonly Dictionary<(TextKind?, string?), Value> padding = [];
            private Value Unused(Value shape, TextSpan span)
            {
                var key = (shape.Kind, shape.Product);
                if (padding.TryGetValue(key, out var known)) return known;
                Value Integer() => Unused(new(0, TextKind.Int), span);
                Value value = shape.Kind switch
                {
                    { } type when Extended(type) => emit("CastChecked", type, [Integer().Slot], span, default),
                    TextKind.Bool => emit("Truth", TextKind.Bool, [Integer().Slot], span, default),
                    TextKind.Long => emit("Widen", TextKind.Long, [Integer().Slot], span, default),
                    TextKind.Text => emit("FormatInt", TextKind.Text, [Integer().Slot], span, default),
                    TextKind.Bytes => emit("Byte", TextKind.Bytes, [Integer().Slot], span, default),
                    TextKind.Lines => emit("SplitLines", TextKind.Lines, [Unused(new(0, TextKind.Text), span).Slot], span, default),
                    TextKind.Record when shape.Product is { } name => Product(name),
                    _ => emit("Const", TextKind.Int, [], span, default, literal: 0)
                };
                return padding[key] = value;

                Value Product(string name)
                {
                    if (!owner.boundFields.TryGetValue(name, out var fields)) return default;
                    // A malformed recursive record has an independent type
                    // diagnostic. Do not recurse again while checking its body.
                    padding[key] = default;
                    // A projected view also carries one integer selector per
                    // operation. Both arms of the join need that same layout.
                    var parts = new int[fields.Length + owner.Methods(owner.records[name]).Length];
                    for (int i = 0; i < fields.Length; i++)
                        parts[i] = Unused(new(0, fields[i].Kind, fields[i].Product), span).Slot;
                    if (parts.Length > fields.Length)
                        Array.Fill(parts, Integer().Slot, fields.Length, parts.Length - fields.Length);
                    return emit("Record", TextKind.Record, parts, span, default, resource: name) with { Product = name };
                }
            }

            private bool InLoop => function.Step != null;
        }
    }
}
