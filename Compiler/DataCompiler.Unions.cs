// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Only declaration copies get these fields. Source and editor nodes
        // retain the individual alternatives and their original payload spans.
        internal static TypeDeclarationSyntax UnionStorage(TypeDeclarationSyntax t)
        {
            if (!t.IsUnion || !t.Fields.IsEmpty) return t;
            var fields = ImmutableArray.CreateBuilder<FieldSyntax>();
            fields.Add(new(t.Name with { Text = "int" }, t.Name with { Text = "caseIndex" }, t.Name.Span)
                { IsPrivate = true });
            foreach (var alternative in t.Cases)
            foreach (var parameter in alternative.Parameters)
                fields.Add(parameter with
                {
                    Name = parameter.Name with { Text = "item" + fields.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    IsPrivate = true
                });
            return t with { Fields = fields.DrainToImmutable() };
        }

        // A record-only entry cannot establish that a caller-supplied
        // discriminator corresponds to exactly one valid alternative.
        private bool ContainsUnion(string type)
        {
            if (!records.ContainsKey(type)) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(type);
            while (pending.TryPop(out var name))
            {
                if (!seen.Add(name) || !records.TryGetValue(name, out var record)) continue;
                if (record.IsUnion) return true;
                foreach (var field in record.Fields) pending.Push(field.Type.Text);
            }
            return false;
        }

        private async Traversal<Value> ConstructCase(TypeDeclarationSyntax type, InvocationSyntax call, Definition function,
            Context scope, Func<ArgumentSyntax, Context, Traversal<Value>> argument, EmitValue emit)
        {
            int tag = 0, first = 1;
            while (tag < type.Cases.Length && type.Cases[tag].Name.Text != call.Name.Text)
                first += type.Cases[tag++].Parameters.Length;
            if (tag == type.Cases.Length)
            {
                Error("GV2134", call.Name.Span, $"'{type.Name.Text}' has no alternative '{call.Name.Text}'.");
                return default;
            }
            int arity = type.Cases[tag].Parameters.Length;
            if (call.Arguments.Length - 1 != arity || call.TypeArgument != null || call.MutParameter != null)
            {
                Error("GV2134", call.Name.Span, $"Expected {arity} ordinary arguments to '{type.Name.Text}.{call.Name.Text}'.");
                return default;
            }
            // Preserve the source type on both the qualifier and label.
            // Editor lookup never needs the private ordinal or column names.
            NoteLocal(((ReferenceSyntax)call.Arguments[0]).Name, TextKind.Record, type.Name.Text);
            NoteLocal(call.Name, TextKind.Record, type.Name.Text);
            var span = call.Span;
            var fields = boundFields[type.Name.Text];
            int[] inputs = new int[fields.Length];
            inputs[0] = emit("Const", TextKind.Int, [], call.Name.Span, scope, literal: tag).Slot;
            // A case has one fixed product representation inside a plan.
            // Inactive cells are total constants, never calls to the other
            // constructors. Share identical padding within this expression.
            var defaults = new Dictionary<TextKind, int>();
            Dictionary<string, int>? products = null;
            for (int i = 1; i < inputs.Length; i++)
            {
                var field = fields[i];
                if (field.Kind is not { } kind || field.Product != null && !recordLayoutsVerified) return default;
                if (i >= first && i < first + arity)
                {
                    var item = call.Arguments[1 + i - first];
                    var value = ConvertPrimitive(await argument(item, scope), kind, item.Span, scope, emit);
                    if (value.Kind != null && (value.Kind != kind || value.Product != field.Product))
                        Error("MS5108", item.Span,
                            $"Expected {DisplayRecord(type.Fields[i].Type.Text)} in '{type.Name.Text}.{call.Name.Text}'.");
                    inputs[i] = value.Slot;
                }
                else inputs[i] = Inactive(field);
            }
            return emit("Record", TextKind.Record, inputs, span, scope, resource: type.Name.Text)
                with { Product = type.Name.Text };

            // Hidden payloads can require a nested layout. Only a verified
            // acyclic product can get here. No user constructor, validator
            // or alternate expression is called for these private cells.
            int Inactive(BoundField field)
            {
                if (field.Product is not { } product)
                {
                    var kind = field.Kind!.Value;
                    if (!defaults.TryGetValue(kind, out int zero)) defaults.Add(kind, zero = Padding(kind));
                    return zero;
                }
                products ??= new(StringComparer.Ordinal);
                if (products.TryGetValue(product, out int padded)) return padded;
                if (arrays.TryGetValue(product, out var array))
                    return products[product] = EmptyArray(array, span, function, scope, emit).Slot;
                int[] cells = [.. boundFields[product].Select(Inactive)];
                return products[product] = emit("Record", TextKind.Record, cells, span, scope, resource: product).Slot;
            }

            int Padding(TextKind kind)
            {
                if (kind == TextKind.Text)
                {
                    UsesInlineText = true;
                    return emit("Text", kind, [], span, scope, text: "").Slot;
                }
                if (kind is TextKind.Bytes or TextKind.Lines)
                {
                    bool lines = kind == TextKind.Lines;
                    UsesLineConstants |= lines;
                    int slot = emit(lines ? "Lines" : "Bytes", kind, [], span, scope).Slot;
                    function.Steps[^1] = function.Steps[^1] with
                    {
                        Bytes = lines ? LineConstants.Encode([]) : new ByteConstant([])
                    };
                    return slot;
                }
                if (kind is TextKind.Long or TextKind.Bool)
                {
                    if (!defaults.TryGetValue(TextKind.Int, out int zero))
                        defaults.Add(TextKind.Int, zero = emit("Const", TextKind.Int, [], span, scope, literal: 0).Slot);
                    return kind == TextKind.Long ? emit("Const64", kind, [zero, zero], span, scope).Slot :
                        emit("Truth", kind, [zero], span, scope).Slot;
                }
                return emit("Const", kind, [], span, scope, literal: 0).Slot;
            }
        }

        private async Traversal<Value> SelectCase(SwitchExpressionSyntax syntax, Value subject, Context scope, Definition function,
            EmitValue emit, Func<SwitchArmSyntax, Context, Value[], Traversal<Value>> bind)
        {
            if (subject.Kind == null) return default;
            if (subject.Product == null || !records.TryGetValue(subject.Product, out var type) || !type.IsUnion)
            {
                Error("GV2135", syntax.Subject.Span, "A switch needs a closed union value.");
                return default;
            }
            var arms = new SwitchArmSyntax[type.Cases.Length];
            int offset = 1;
            var slots = new Dictionary<string, (int Index, int Offset)>(StringComparer.Ordinal);
            foreach (var (index, option) in type.Cases.Index())
            {
                slots.Add(option.Name.Text, (index, offset));
                offset += option.Parameters.Length;
            }
            foreach (var arm in syntax.Arms)
            {
                if (!slots.TryGetValue(arm.Case.Text, out var position))
                {
                    Error("GV2135", arm.Case.Span, $"'{type.Name.Text}' has no alternative '{arm.Case.Text}'.");
                    return default;
                }
                int i = position.Index;
                if (arms[i] != null)
                {
                    Error("GV2135", arm.Case.Span, $"The '{arm.Case.Text}' arm already has a value.");
                    return default;
                }
                int count = type.Cases[i].Parameters.Length;
                if (arm.Bindings.Length != count)
                {
                    Error("GV2135", arm.Case.Span, $"Expected {count} bindings for '{arm.Case.Text}'.");
                    return default;
                }
                arms[i] = arm;
            }
            if (arms.Any(a => a == null))
            {
                var missing = type.Cases.Where((_, i) => arms[i] == null).Select(c => c.Name.Text);
                Error("GV2136", syntax.Keyword.Span,
                    $"Switch on '{type.Name.Text}' is missing {string.Join(", ", missing)}.");
                return default;
            }

            // Read one discriminator, regardless of arm order. Branch by
            // declaration ordinal to bound guard depth. Every payload read
            // stays under its own selected path. No fallthrough or default.
            NoteLocal(syntax.Keyword, TextKind.Record, type.Name.Text);
            foreach (var arm in syntax.Arms) NoteLocal(arm.Case, TextKind.Record, type.Name.Text);
            int begin = function.Steps.Count;
            var tag = emit("Field", TextKind.Int, [subject.Slot], syntax.Subject.Span, scope, literal: 0);
            if (arms.Length == 1)
            {
                // Even a single-case switch returning a constant observes
                // failure of the producer, without settling unused fields.
                var gated = scope with { Start = begin, End = begin + 1 };
                var single = await Leaf(arms[0], gated);
                return emit("Copy", single.Kind, [single.Slot], syntax.Span, gated) with { Product = single.Product };
            }
            return await Branch(0, arms.Length, scope);

            Traversal<Value> Leaf(SwitchArmSyntax arm, Context at)
            {
                var values = new Value[arm.Bindings.Length];
                int first = slots[arm.Case.Text].Offset;
                for (int i = 0; i < values.Length; ++i)
                    values[i] = boundFields[type.Name.Text][first + i].Project(subject, arm.Bindings[i].Span, at, emit);
                return bind(arm, at, values);
            }

            async Traversal<Value> Branch(int start, int end, Context at)
            {
                if (end - start == 1) return await Leaf(arms[start], at);
                int mid = (start + end) / 2;
                var pivot = emit("Const", TextKind.Int, [], syntax.Keyword.Span, at, literal: mid);
                var test = emit("Less", TextKind.Int, [tag.Slot, pivot.Slot], syntax.Keyword.Span, at);
                var left = await Branch(start, mid, at.Under(test.Slot + 1));
                var right = await Branch(mid, end, at.Under(-test.Slot - 1));
                return SelectValue(test, left, right, arms[start].Value.Span, arms[mid].Value.Span,
                    syntax.Span, at, emit);
            }
        }

        // A switch uses the same type joins as an ordinary if expression.
        private Value SelectValue(Value predicate, Value yes, Value no, TextSpan thenSpan, TextSpan elseSpan,
            TextSpan span, Context scope, EmitValue emit)
        {
            if (unified && CommonPrimitive(yes, no) is { } common)
            {
                yes = ConvertPrimitive(yes, common, thenSpan, scope.Under(predicate.Slot + 1), emit);
                no = ConvertPrimitive(no, common, elseSpan, scope.Under(-(predicate.Slot + 1)), emit);
            }
            if (yes.Product != no.Product)
                Error("MS5108", elseSpan, "Both arms require the same record type.");
            if (yes.Kind is { } expected && no.Kind is { } actual && expected != actual)
                Error("MS5108", elseSpan,
                    $"Expected {DescribeType(expected, yes.Product)} in the alternate arm, got {DescribeType(actual, no.Product)}.");
            var selected = emit("Select", yes.Kind == no.Kind ? yes.Kind : null,
                [predicate.Slot, yes.Slot, no.Slot], span, scope) with { Product = yes.Product };
            if (Word(selected.Kind) && yes.Constant is { } lo && no.Constant is { } hi)
                selected = selected with { Constant = Int128.Min(lo, hi), Upper = Int128.Max(yes.Upper ?? lo, no.Upper ?? hi) };
            return selected;
        }
    }

    internal static CompilationUnitSyntax WithUnionStorage(CompilationUnitSyntax root) =>
        root.Types.Any(t => t.IsUnion && t.Fields.IsEmpty)
            ? root with { Types = [.. root.Types.Select(Analysis.UnionStorage)] } : root;
}
