// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Step definitions never enter source lookup. Resolve their names in a
        // separate table so adding a loop cannot expose a callable helper.
        private readonly Dictionary<string, Definition> loopSteps = new(StringComparer.Ordinal);
        private int nextLoop;

        public bool UsesCharacters { get; private set; }
        public bool UsesArrayIteration { get; private set; }

        // Array cursors visit indices. Keep the original receiver as a separate
        // capture even if a body assignment replaces the source local.
        private readonly record struct LoopInput(string Operation, TextKind Item, int Slot, ArrayLayout? Array = null);

        private LoopInput LoopSource(SyntaxToken keyword, Value source, TextSpan span, SyntaxToken name,
            SyntaxToken? annotation, FunctionSyntax function, Context scope, EmitValue emit)
        {
            bool each = keyword.Text == "foreach";
            if (each && unified && !OriginalLayout && source.Product is { } product &&
                arrays.TryGetValue(product, out var array))
            {
                UsesArrayIteration = true;
                NoteLocal(keyword, TextKind.Record, array.Name);
                bool record = records.ContainsKey(array.Element);
                var element = record ? TextKind.Record : array.Columns[0];
                NoteLocal(name, element, record ? array.Element : null);
                if (annotation != null)
                {
                    var type = LexicalType(annotation, function);
                    if (TypeOf(type) != element || record && type.Text != array.Element)
                        Error("GV2034", annotation.Span,
                            $"This array yields '{DisplayRecord(array.Element)}' items. Use 'var' to infer the foreach item type.");
                }
                return new("Iterate", TextKind.Int, ArrayCount(source, array, span, scope, emit), array);
            }

            var kind = source.Kind;
            if (!each)
            {
                if (kind is not null and not TextKind.Int)
                    Error("GV2034", span, "Expected an int for the exclusive loop bound.");
                NoteLocal(name, TextKind.Int);
                return new("Iterate", TextKind.Int, source.Slot);
            }
            bool text = unified && kind == TextKind.Text;
            var item = text ? TextKind.Char : TextKind.Int;
            if (kind is not null && !text && kind is not (TextKind.Bytes or TextKind.View))
                Error("GV2034", span, OriginalLayout
                    ? "Expected a string, bytes or a byte view after 'in'."
                    : "Expected an owned array, string, bytes or byte view after 'in'.");
            else if (kind != null && annotation != null && TypeOf(LexicalType(annotation, function)) != item)
                Error("GV2034", annotation.Span,
                    $"This sequence yields '{Name(item)}' items. Use 'var' to infer the foreach item type.");
            UsesCharacters |= text;
            NoteLocal(name, item);
            return new(text ? "IterateText" : "IterateBytes", item, source.Slot);
        }

        // The header is bound in the enclosing scope. The index doesn't exist
        // until the first visit. Keep the zero spelling on its original wire.
        private Value? BindInitial(ExpressionSyntax? initial, Context scope,
            Func<ExpressionSyntax, Context, bool, Value> expression, EmitValue emit)
        {
            if (initial == null) return null;
            var value = ConvertPrimitive(expression(initial, scope, false), TextKind.Int, initial.Span, scope, emit);
            if (value.Kind is not null and not TextKind.Int)
                Error("GV2034", initial.Span, "Expected an int for the starting loop index.");
            return value;
        }

        private void BindLoop(LoopSyntax loop, Definition owner, Dictionary<string, Value> locals,
            HashSet<string> declared, Dictionary<string, BoundLambda> localFunctions, Context scope,
            Func<ExpressionSyntax, Context, bool, Value> expression, EmitValue emit)
        {
            bool each = loop.Keyword.Text == "foreach";
            var initial = BindInitial(loop.Initial, scope, expression, emit);
            var source = expression(loop.Source, scope, false);
            if (!each) source = ConvertPrimitive(source, TextKind.Int, loop.Source.Span, scope, emit);
            var cursor = LoopSource(loop.Keyword, source, loop.Source.Span, loop.Name,
                loop.DeclaredType, owner.Syntax, scope, emit);
            string name = loop.Target.Text;
            if (!locals.TryGetValue(name, out var seed) || owner.Syntax.Parameters.Any(p => p.Text == name) ||
                seed.Kind is null or TextKind.Record or TextKind.View)
            {
                Error("GV2035", loop.Target.Span, "Assign to a previously declared, owned scalar local.");
                return;
            }
            if (declared.Contains(loop.Name.Text))
            {
                Error("GV2035", loop.Name.Span, $"The loop variable '{loop.Name.Text}' hides an existing binding.");
                return;
            }
            if (!each)
                foreach (var reference in loop.Source.DescendantNodes().OfType<ReferenceSyntax>())
                    if (reference.Name.Text == name)
                        Error("GV2034", reference.Name.Span, "The bound must be fixed before the first update. Save its initial value in a local.");

            // Bind references, not forced values. A local used on just one
            // branch may carry a recoverable fault, a read or a validation.
            List<SyntaxToken> names = [loop.Target, loop.Name];
            List<TextKind?> kinds = [seed.Kind, cursor.Item];
            List<int> inputs = [cursor.Slot, seed.Slot];
            List<string?> products = [null, null];
            if (initial is { } first)
            {
                cursor = cursor with { Operation = "IterateRange" };
                inputs[0] = first.Slot;
                names.Add(loop.Keyword with { Text = "$end" });
                kinds.Add(TextKind.Int);
                products.Add(null);
                inputs.Add(source.Slot);
            }
            if (cursor.Array != null)
            {
                names.Add(loop.Keyword with { Text = "$sequence" });
                kinds.Add(TextKind.Record);
                products.Add(cursor.Array.Name);
                inputs.Add(source.Slot);
            }
            var seen = new HashSet<string>(StringComparer.Ordinal) { name, loop.Name.Text };
            foreach (var statement in loop.Body.OfType<LetSyntax>())
                if (locals.ContainsKey(statement.Name.Text) || localFunctions.ContainsKey(statement.Name.Text))
                    Error("GV2035", statement.Name.Span, $"The loop local '{statement.Name.Text}' hides an existing binding.");
            foreach (var part in loop.Body.Cast<SyntaxNode>().Append(loop.Update))
            foreach (var item in part.DescendantNodes().OfType<ReferenceSyntax>())
            {
                if (!locals.TryGetValue(item.Name.Text, out var capture) || !seen.Add(item.Name.Text)) continue;
                if (capture.Kind is null or TextKind.View)
                {
                    Error("GV2035", item.Name.Span, "A borrowed view cannot be captured. Bind Retain(view) before the loop.");
                    return;
                }
                names.Add(item.Name);
                kinds.Add(capture.Kind);
                products.Add(capture.Product);
                inputs.Add(capture.Slot);
            }

            var inherited = LiftFunctions(loop.Body.Cast<SyntaxNode>().Append(loop.Update), localFunctions, (outer, alias) =>
            {
                if (outer.Kind is null or TextKind.View)
                    Error("GV2035", alias.Span, "A borrowed view cannot be captured. Bind Retain(view) before the loop.");
                names.Add(alias);
                kinds.Add(outer.Kind);
                products.Add(outer.Product);
                inputs.Add(outer.Slot);
                return outer with { Slot = names.Count - 1 };
            });
            if (kinds.Any(k => k is null or TextKind.View)) return;
            string key;
            do { key = "Loop" + nextLoop++.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (functions.ContainsKey(key));
            var syntax = new FunctionSyntax(loop.Keyword with { Text = key }, [.. names], [], [], loop.Span)
            {
                DeclaringType = owner.Syntax.DeclaringType, PackageOrigin = owner.Syntax.PackageOrigin, StringAlias = owner.Syntax.StringAlias,
                PrimitiveAliases = owner.Syntax.PrimitiveAliases,
                ParameterTypes = [.. kinds.Select((k, i) => loop.Keyword with { Text = products[i] ?? Name(k!.Value) })],
                ReturnType = loop.Keyword with { Text = Name(seed.Kind.Value) }
            };
            var step = new Definition(syntax, seed.Kind, [.. kinds])
                { Loop = loop, LexicalOwner = owner.LexicalOwner ?? owner };
            loopSteps.Add(key, step);
            Bind(step, inherited, enclosing: declared, iterationArray: cursor.Array);
            ProjectCaptures(step, owner, inputs, scope, emit);
            locals[name] = emit(cursor.Operation, seed.Kind, [.. inputs], loop.Span, scope, resource: key);
        }

        private void CheckLoopBodies()
        {
            if (loopSteps.Count == 0) return;
            // Promote only a step whose verified dependency graph now enters
            // another iteration. The historical IterationResult stays closed.
            var nested = new HashSet<Definition>();
            foreach (var definition in dependencyOrder)
            {
                bool contains = definition.Steps.Any(s => Iteration.IsOperation(s.Op) || s.Op is "Fold" or "FoldBytes" ||
                    s.Target != null && nested.Contains(s.Target));
                if (contains) nested.Add(definition);
                if (definition.IsStep)
                {
                    bool structured = contains || definition.Step?.Product == true || definition.Barrier != null;
                    UsesBlocks |= structured;
                    var result = definition.Steps[^1];
                    definition.Steps[^1] = result with
                    {
                        Op = structured ? "BlockResult" : "IterationResult"
                    };
                }
            }
        }
    }
}
