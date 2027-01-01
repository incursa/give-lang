// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using System.Globalization;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed record Carried(SyntaxToken Name, TextKind Kind, string? Product, int Width);
    private sealed record BlockStep(RepeatSyntax Syntax, Definition Destination, Carried[] Locals,
        bool Returns, bool LazyRecord, SyntaxToken? Cursor)
    {
        public TextKind? ReturnKind { get; set; }
        public string? ReturnRecord { get; set; }
        public List<TextKind> ReturnLeaves { get; } = [];
        public IndexedRow? ReturnedRow { get; set; }
        public int Width { get; } = Locals.Sum(c => c.Width);
        // A record field can fault even when the value replacing its parent is
        // independent. Keep that field lazy even for a one-field product.
        public bool Product => Returns || Width > 1 || LazyRecord;
    }

    private sealed partial class Analysis
    {
        public bool UsesRecordReturns { get; private set; }
        public bool UsesRecordState { get; private set; }

        private sealed partial class Blocks
        {
            // Find lexical inputs and writes before lifting the body. The
            // iteration variable is a new binding. Outer producers that never
            // change stay references into this invocation, even at depth > 1.
            private Flow Loop(RepeatSyntax loop, Context scope, SyntaxToken? progress = null)
            {
                bool each = loop.Keyword.Text == "foreach";
                var initial = owner.BindInitial(loop.Initial, scope, expression, emit);
                var source = expression(loop.Source, scope, false);
                if (!each) source = convert(source, TextKind.Int, loop.Source.Span, scope);
                var cursor = owner.LoopSource(loop.Keyword, source, loop.Source.Span, loop.Name,
                    loop.DeclaredType, function.Syntax, scope, emit);
                if (declared.Contains(loop.Name.Text))
                {
                    owner.Error("GV2035", loop.Name.Span, $"The loop variable '{loop.Name.Text}' hides an existing binding.");
                    return Next;
                }

                var destination = function.Step?.Destination ?? function;
                var writes = new Dictionary<string, Carried>(StringComparer.Ordinal);
                var reads = new Dictionary<string, SyntaxToken>(StringComparer.Ordinal);
                bool returns = false;
                foreach (var use in loop.Body.DescendantNodes().OfType<ReferenceSyntax>())
                    if (values.ContainsKey(use.Name.Text)) reads.TryAdd(use.Name.Text, use.Name);
                foreach (var node in loop.Body.LocalNodes())
                {
                    switch (node)
                    {
                        case TransferSyntax { Kind: Transfer.Return }:
                            returns = true;
                            break;
                        case LetSyntax or RepeatSyntax when node is StatementSyntax local && declared.Contains(local.Name.Text):
                            owner.Error("GV2035", local.Name.Span, $"The loop local '{local.Name.Text}' hides an existing binding.");
                            break;
                        case AssignmentSyntax update when values.TryGetValue(update.Name.Text, out var previous):
                            if (readOnly.Contains(update.Name.Text) || previous.Kind is null or TextKind.View ||
                                previous.Kind == TextKind.Record && !owner.RecordState(previous))
                            {
                                owner.Error("GV2035", update.Name.Span, "Assign to a previously declared, writable local with an owned scalar or concrete record type.");
                                return Next;
                            }
                            int width = previous.Product is { } p ? owner.TransportWidth(p) : 1;
                            writes.TryAdd(update.Name.Text, new(update.Name, previous.Kind.Value, previous.Product, width));
                            break;
                    }
                }
                if (!each)
                    foreach (var reference in loop.Source.DescendantNodes().OfType<ReferenceSyntax>())
                        if (writes.ContainsKey(reference.Name.Text))
                            owner.Error("GV2034", reference.Name.Span,
                                "The bound must be fixed before the first update. Save its initial value in a local.");
                var change = writes.Values.ToArray();
                // Preserve the existing scalar path for a one-column array.
                bool lazyRecord = change.Any(c => c.Product is { } record && !owner.ContainsArray(record));
                owner.UsesRecordState |= lazyRecord;
                var spec = new BlockStep(loop, destination, change, returns, lazyRecord, progress);
                bool product = spec.Product;
                var fields = new List<Value>();
                foreach (var local in change) ProjectLeaves(values[local.Name.Text], loop.Span, scope, fields.Add);
                var stateKind = product ? TextKind.Record : fields.Count == 1 ? fields[0].Kind!.Value : TextKind.Int;
                SyntaxToken Token(string text) => loop.Keyword with { Text = text };
                var stateName = !product && change is [{ Product: null } single] ? single.Name : Token("$state");
                List<SyntaxToken> formals = [stateName, loop.Name];
                List<SyntaxToken> types = [Token("$state"), Token(Name(cursor.Item))];
                List<TextKind?> kinds = [stateKind, cursor.Item];
                List<int> args = [cursor.Slot, 0];
                if (initial is { } first)
                {
                    cursor = cursor with { Operation = "IterateRange" };
                    args[0] = first.Slot;
                    formals.Add(Token("$end"));
                    types.Add(Token("int"));
                    kinds.Add(TextKind.Int);
                    args.Add(source.Slot);
                }
                if (cursor.Array != null)
                {
                    formals.Add(Token("$sequence"));
                    types.Add(Token(cursor.Array.Name));
                    kinds.Add(TextKind.Record);
                    args.Add(source.Slot);
                }
                foreach (var (name, token) in reads)
                {
                    if (writes.ContainsKey(name)) continue;
                    var value = values[name];
                    if (value.Kind is null or TextKind.View)
                    {
                        owner.Error("GV2035", token.Span,
                            "A borrowed view cannot be captured. Bind Retain(view) before the loop.");
                        return Next;
                    }
                    formals.Add(token);
                    types.Add(Token(value.Product ?? Name(value.Kind.Value)));
                    kinds.Add(value.Kind);
                    args.Add(value.Slot);
                }

                var inherited = LiftFunctions([loop.Body], localFunctions, (outer, alias) =>
                {
                    if (outer.Kind is null or TextKind.View)
                    {
                        owner.Error("GV2035", alias.Span, "A borrowed view cannot be captured. Bind Retain(view) before the loop.");
                        return default;
                    }
                    formals.Add(alias);
                    types.Add(Token(outer.Product ?? Name(outer.Kind.Value)));
                    kinds.Add(outer.Kind);
                    args.Add(outer.Slot);
                    return outer with { Slot = formals.Count - 1 };
                });
                string key;
                do { key = "Loop" + owner.nextLoop++.ToString(CultureInfo.InvariantCulture); }
                while (owner.functions.ContainsKey(key));
                var syntax = new FunctionSyntax(Token(key), [.. formals], [], [], loop.Span)
                {
                    DeclaringType = function.Syntax.DeclaringType, PackageOrigin = function.Syntax.PackageOrigin,
                    ParameterTypes = [.. types], StringAlias = function.Syntax.StringAlias,
                    PrimitiveAliases = function.Syntax.PrimitiveAliases
                };
                var step = new Definition(syntax, stateKind, [.. kinds])
                    { Step = spec, LexicalOwner = function.LexicalOwner ?? function };
                owner.loopSteps.Add(key, step);
                // A block lambda can infer its result from a return in the
                // innermost loop. Bind that child first, then close the port.
                owner.Bind(step, inherited, enclosing: declared, iterationArray: cursor.Array);
                if (returns)
                {
                    if (spec.ReturnKind == TextKind.Record && spec.ReturnRecord == null) return Next;
                    if (spec.ReturnKind is null or TextKind.View)
                    {
                        owner.Error("GV2044", loop.Keyword.Span, "The loop return port needs an owned scalar or concrete record.");
                        return Next;
                    }
                    fields.Add(Truth(false, loop.Span, scope));
                    if (spec.ReturnRecord != null)
                        foreach (var kind in spec.ReturnLeaves) fields.Add(Unused(new(0, kind), loop.Span));
                    else fields.Add(Unused(new(0, spec.ReturnKind), loop.Span));
                }
                var seed = product ? emit("BlockState", TextKind.Record, fields.Select(v => v.Slot).ToArray(), loop.Span, scope)
                    : fields.Count == 1 ? fields[0] : emit("Const", TextKind.Int, [], loop.Span, scope, literal: 0);
                step.SetStepType(product ? "locals." + string.Join('.', fields.Select(v => Name(v.Kind!.Value))) : Name(stateKind));
                args[1] = seed.Slot;
                // Capture projection rewrites the argument list. Keep the
                // caller's original array cell for a deferred element read.
                int receiver = spec.ReturnedRow is { } row ? args[row.Receiver] : -1;
                owner.ProjectCaptures(step, function, args, scope, emit);
                var final = emit(cursor.Operation, seed.Kind, [.. args], loop.Span, scope, resource: key);
                int offset = 0;
                foreach (var local in change)
                {
                    values[local.Name.Text] = Restore(final, product, offset, local.Kind, local.Product,
                        loop.Span, scope);
                    offset += local.Width;
                }
                if (!returns) return Next;
                var returned = Field(final, spec.Width, TextKind.Bool, loop.Span, scope);
                var flag = emit("Flag", TextKind.Int, [returned.Slot], loop.Span, scope);
                var tag = Select(flag.Slot, Tag(new(Paths.Return), loop.Span, scope),
                    Tag(Next, loop.Span, scope), loop.Span, scope);
                Value payload;
                if (spec.ReturnedRow is { } read)
                {
                    var index = Field(final, spec.Width + 1, TextKind.Int, read.Span, scope);
                    var array = new Value(receiver, TextKind.Record, read.ArrayType);
                    var item = owner.ArrayRead(array, owner.arrays[read.ArrayType], index.Slot, read.Span,
                        scope.Under(flag.Slot + 1), emit, function);
                    payload = Select(flag.Slot, item, Unused(item, loop.Span), loop.Span, scope);
                }
                else payload = Restore(final, true, spec.Width + 1, spec.ReturnKind!.Value, spec.ReturnRecord,
                    loop.Span, scope);
                return new(Paths.Next | Paths.Return, tag, payload);
            }

            private Value Truth(bool value, TextSpan span, Context scope)
            {
                var bit = emit("Const", TextKind.Int, [], span, scope, literal: value ? 1 : 0);
                return emit("Truth", TextKind.Bool, [bit.Slot], span, scope);
            }

            private Value Field(Value state, int index, TextKind kind, TextSpan span, Context scope) =>
                emit("BlockField." + index.ToString(CultureInfo.InvariantCulture), kind, [state.Slot], span, scope);

            internal int Step(BlockStep step)
            {
                var span = step.Syntax.Span;
                int offset = 0;
                foreach (var local in step.Locals)
                {
                    string name = local.Name.Text;
                    if (step.Product || local.Product != null)
                    {
                        declared.Add(name);
                        values[name] = Restore(new(0, function.Parameters[0]), step.Product, offset,
                            local.Kind, local.Product, local.Name.Span, default);
                    }
                    offset += local.Width;
                    readOnly.Remove(name);
                }

                // Use the ordinary continue signal as the entry destination.
                // A pure lexical wrapper adds no slot to a simple update.
                var proceed = Truth(false, span, default);
                var flow = Scoped(step.Syntax.Body, default);
                // Continue and fallthrough publish their updates to the next
                // visit. Break consumes only this cursor. Return additionally
                // carries a typed payload back across each enclosing loop.
                const Paths stopPaths = Paths.Break | Paths.Return;
                Value stop = (flow.Paths & stopPaths) == 0 ? proceed :
                    (flow.Paths & ~stopPaths) == 0 ? Truth(true, span, default) :
                    emit("AtLeast", TextKind.Bool, [Tag(flow, span, default).Slot,
                        Tag(new(Paths.Break), span, default).Slot], span, default);
                if (step.Cursor is { } cursor && (flow.Paths & ~stopPaths) != 0)
                {
                    // Variable strides can exhaust the interval before the
                    // range driver runs out of visits. Stop on this update,
                    // without charging for an extra test beyond the bound.
                    var reached = emit("AtLeast", TextKind.Bool,
                        [values[cursor.Text].Slot, values["$end"].Slot], cursor.Span, default);
                    if ((flow.Paths & stopPaths) == 0) stop = reached;
                    else
                    {
                        var flag = emit("Flag", TextKind.Int, [stop.Slot], cursor.Span, default);
                        stop = Select(flag.Slot, stop, reached, cursor.Span, default);
                    }
                }
                var outputs = new List<int>();
                foreach (var local in step.Locals)
                    ProjectLeaves(values[local.Name.Text], span, default, value => outputs.Add(value.Slot));
                if (step.Returns)
                {
                    var returned = flow.Paths == Paths.Return ? Truth(true, span, default) :
                        (flow.Paths & Paths.Return) == 0 ? Truth(false, span, default) :
                        emit("Same", TextKind.Bool, [Tag(flow, span, default).Slot,
                            Tag(new(Paths.Return), span, default).Slot], span, default);
                    step.ReturnKind = step.Destination.Result ?? flow.Result?.Kind;
                    outputs.Add(returned.Slot);
                    if (step.ReturnKind == TextKind.Record)
                    {
                        if (owner.errors.Count != 0) return 0;
                        if (flow.Result is not { Product: { } name } value ||
                            !owner.layouts.ContainsKey(name) ||
                            owner.records[name].Kind != DeclarationKind.Record ||
                            name.StartsWith("record.", StringComparison.Ordinal))
                        {
                            owner.Error("GV2044", step.Syntax.Keyword.Span,
                                "The loop return port needs an owned scalar or concrete source record.");
                            return 0;
                        }
                        int width = owner.TransportWidth(name);
                        bool largeStep = function.Parameters.Length + function.Steps.Count + width > MaxSteps;
                        if ((width > 1 || largeStep) && ReturnIndex(step, value) is int index)
                        {
                            outputs.Add(index);
                            step.ReturnLeaves.Add(TextKind.Int);
                        }
                        else ProjectLeaves(value, span, default, part =>
                        {
                            outputs.Add(part.Slot);
                            step.ReturnLeaves.Add(part.Kind!.Value);
                        });
                        owner.UsesRecordReturns = true;
                        step.ReturnRecord = name;
                    }
                    else outputs.Add((flow.Result ?? Unused(new(0, step.ReturnKind), span)).Slot);
                }
                int state = step.Product ? emit("BlockState", TextKind.Record, [.. outputs], span, default).Slot :
                    outputs.Count == 0 ? 0 : outputs[0];
                return emit("BlockResult", function.Result, [stop.Slot, state], span, default).Slot;
            }
        }
    }
}
