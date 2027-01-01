// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private static string RetainHint(TextKind expected, TextKind actual) =>
            expected == TextKind.Bytes && actual == TextKind.View
                ? " Use Retain(view) to copy the selected bytes." : "";

        private async Traversal<Value> BindIndex(IndexExpressionSyntax index, Definition function, Context scope,
            Func<ExpressionSyntax, Context, Traversal<Value>> bind, EmitValue emit)
        {
            // Bind occurrences once, independently of the number of size and
            // distance checks that will use the resulting slots.
            if (Collection(index.Receiver) is { } collection)
            {
                if (index.Range != null || index.Start == null || index.Replacement != null ||
                    collection.Kind == Monad.Computation.Frozen.FrozenKind.Set ||
                    index.Start.FromEnd != null && collection.Kind != Monad.Computation.Frozen.FrozenKind.Array)
                {
                    Error("GV2088", index.Span, "Read an array position or map key. Use Contains(set, key) for a set.");
                    return default;
                }
                var key = await bind(index.Start.Distance, scope);
                if (index.Start.FromEnd != null)
                {
                    if (key.Kind != TextKind.Int)
                    {
                        Error("GV2032", index.Start.Span, "Expected an int distance.");
                        return default;
                    }
                    int sizeSlot = CollectionCount(collection, index.Receiver.Span, scope, emit).Slot;
                    key = new(CheckedOffset(index.Start, key.Slot, sizeSlot, Constant(0), Constant(-1)), TextKind.Int);
                }
                RecordIndex(index, functions[collection.Output].Syntax.ReturnType!.Text);
                return CollectionLookup(collection, key, false, index.Start.Span, index.Span, scope, emit);
            }
            var receiver = await bind(index.Receiver, scope);
            if (unified && Word(receiver.Kind) && index.Range == null && index.Start is { } position)
            {
                RecordIndex(index, "bit");
                var distance = await bind(position.Distance, scope);
                Value? bit = index.Replacement == null ? null : await bind(index.Replacement, scope);
                return NumericAccess(receiver, distance, bit, position.FromEnd != null, index.Span,
                    position.Span, index.Replacement?.Span, scope, emit);
            }
            if (index.Replacement != null)
            {
                string reason = receiver.Product != null && arrays.ContainsKey(receiver.Product)
                    ? "Array values are immutable. Use ReplaceAt(array, index, value) and keep the returned array."
                    : receiver.Kind == TextKind.Text
                        ? "Text is immutable. Indexed assignment requires an integer local."
                        : "Indexed assignment requires an integer local. Use ReplaceByte to update owned bytes.";
                Error("GV2075", index.Receiver.Span, reason);
                return default;
            }
            bool valid = true;
            if (receiver.Product is { } product && arrays.TryGetValue(product, out var array))
            {
                if (index.Range != null || index.Start == null)
                {
                    Error("GV2031", index.Span, "Use a single index into an owned array.");
                    return default;
                }
                RecordIndex(index, DisplayRecord(product));
                int value = await Distance(index.Start);
                if (!valid) return default;
                if (index.Start.FromEnd != null)
                {
                    // Reuse the range guard. ^int.MinValue must be a bounds
                    // failure even though subtracting it would overflow.
                    int sizeSlot = ArrayCount(receiver, array, index.Receiver.Span, scope, emit);
                    value = CheckedOffset(index.Start, value, sizeSlot, Constant(0), Constant(-1));
                }
                return ArrayRead(receiver, array, value, index.Span, scope, emit, function);
            }
            bool character = receiver.Kind == TextKind.Text;
            if (character && index.Range != null && OriginalLayout)
            {
                Error("GV2031", index.Span, "Unicode scalar ranges require current Give. Remove --legacy-text or --rebuild-original.");
                return default;
            }
            var required = index.Range == null ? CollectionAccess.Index : CollectionAccess.Slice | CollectionAccess.Count;
            if (index.Start?.FromEnd != null) required |= CollectionAccess.Count;
            if (!unified || GiveCollection.Describe(receiver.Kind)?.Supports(required) != true)
            {
                valid = false;
                if (receiver.Kind != null || receiver.Product != null)
                {
                    string type = receiver.Product ?? Name(receiver.Kind!.Value);
                    string detail = receiver.Kind switch
                    {
                        TextKind.Text => "Use a Unicode scalar index or a half-open text range in Give.",
                        TextKind.Lines => "Count alone does not provide positional access.",
                        TextKind.Ints or TextKind.Longs or TextKind.Slices =>
                            "A streaming source cannot be traversed to calculate an index.",
                        _ => "Index text, bytes, a scoped byte view or an integer word."
                    };
                    Error("GV2031", index.Receiver.Span, $"Cannot index {type}. {detail}");
                }
            }
            int first = await Distance(index.Start), last = await Distance(index.End);
            if (!valid) return default;

            bool element = index.Range == null;
            RecordIndex(index, character ? (element ? "char" : "text") : element ? "int" : "view");
            // The range primitive checks both forward endpoints itself. A
            // count is only needed for omitted ends and from-end distances.
            bool needsCount = !element && (!character || index.End == null) ||
                index.Start?.FromEnd != null || index.End?.FromEnd != null;
            int zero = character && !needsCount && index.Start != null ? -1 : Constant(0);
            int size = !needsCount ? -1 : emit(character ? "CodePointCount" : "ByteCount",
                TextKind.Int, [receiver.Slot], index.Receiver.Span, scope).Slot;
            int invalid = -1;
            int start = index.Start == null ? zero : Offset(index.Start, first);
            if (character && !element)
            {
                UsesExtendedText = true;
                int limit = index.End == null ? size : Offset(index.End, last);
                return emit("CodePointRange", TextKind.Text, [receiver.Slot, start, limit], index.Span, scope);
            }
            if (character)
            {
                // CodePointAt determines Bounds, including ^0. Length counts
                // UTF-16 units and must never be used to locate a scalar.
                UsesPrimitives = true;
                var scalar = emit("CodePointAt", TextKind.Int, [receiver.Slot, start], index.Span, scope);
                return emit("CastChecked", TextKind.Char, [scalar.Slot], index.Span, scope);
            }
            int length = element ? Constant(1) : emit("Sub", TextKind.Int,
                [index.End == null ? size : Offset(index.End, last), start], index.Span, scope).Slot;
            var view = emit("Slice", TextKind.View, [receiver.Slot, start, length], index.Span, scope);
            // Slice supplies the same Bounds failure for ranges and elements.
            // ByteAt on its own retains the historical InvalidValue behavior.
            return element ? emit("ByteAt", TextKind.Int, [view.Slot, zero], index.Span, scope) : view;

            async Traversal<int> Distance(IndexEndpointSyntax? endpoint)
            {
                if (endpoint == null) return -1;
                var value = ConvertPrimitive(await bind(endpoint.Distance, scope), TextKind.Int, endpoint.Distance.Span, scope, emit);
                if (value.Kind != TextKind.Int)
                {
                    valid = false;
                    if (value.Kind != null || value.Product != null)
                        Error("GV2032", endpoint.Distance.Span,
                            $"Expected an int distance, got {value.Product ?? Name(value.Kind!.Value)}." +
                            (value.Kind == TextKind.Long ? " Use Narrow(value) for a checked conversion." : ""));
                }
                return value.Slot;
            }

            int Constant(int n) => emit("Const", TextKind.Int, [], index.Span, scope, literal: n).Slot;

            int Offset(IndexEndpointSyntax endpoint, int n)
            {
                if ((element || character) && endpoint.FromEnd == null) return n;
                // First reduce both endpoints to -1 or [0, size]. Under the
                // byte length limit even a reversed pair then fits an int.
                // Guard size - n so ^int.MinValue cannot create an overflow.
                if (invalid < 0) invalid = Constant(-1);
                return CheckedOffset(endpoint, n, size, zero, invalid);
            }

            int CheckedOffset(IndexEndpointSyntax endpoint, int n, int size, int zero, int invalid)
            {
                var span = endpoint.Span;
                int negative = emit("Less", TextKind.Int, [n, zero], span, scope).Slot;
                int past = emit("Less", TextKind.Int, [size, n], span, scope).Slot;
                int bad = emit("BitOr", TextKind.Int, [negative, past], span, scope).Slot;
                int offset = endpoint.FromEnd == null ? n :
                    emit("Sub", TextKind.Int, [size, n], span, scope.Under(-bad - 1)).Slot;
                return emit("Select", TextKind.Int, [bad, invalid, offset], span, scope).Slot;
            }
        }
    }
}
