// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        private readonly record struct Word(Op Operation, int Width, int Left, int Right);
        private readonly Dictionary<int, Word> words = [];
        private readonly HashSet<int> reducedWords = [];

        // Work on the original verified body. A parameter can be an operand,
        // never an instruction that we look through into a caller or visit.
        private void FindWords(Plan body, int[]? map = null)
        {
            if (!plan.UsesPrimitives) return;
            int Local(int id) => map == null ? id : map[id];
            foreach (var step in body.Steps)
            {
                var root = step.Activity;
                if (root is not { Type: "byte" or "ushort" or "uint", Name: "CastChecked" } and
                    not { Type: "ulong", Name: "BitOr" }) continue;
                var match = new WordExpression(body, root).Reduce();
                if (match is not { } word) continue;
                words.Add(Local(root.Id), word with { Left = Local(word.Left), Right = Local(word.Right) });
            }
        }

        private void EmitWord(Activity a, Path path, Word word, int target)
        {
            // The original expressions first demand the left operand and
            // then the right. Only interior, total arithmetic disappears.
            Demand(word.Left, path);
            Demand(word.Right, path);
            Get(slots[word.Left]);
            Get(slots[word.Right]);
            Emit(word.Operation);
            Normalize(a.Type);
            Set(target);
            reducedWords.Add(a.Id);
        }

        private sealed class WordExpression(Plan body, Activity root)
        {
            private Activity At(int id) => body.Steps[id - 1].Activity;
            private bool Local(Activity a) => a.Effect == Effect.Pure && a.After.IsEmpty &&
                a.Guards.All(root.Guards.Contains);

            private bool Pair(int id, string op, out int x, out int y)
            {
                var a = At(id);
                x = y = 0;
                if (a.Name != op || a.Type != "ulong" || a.Form != Form.Apply ||
                    a.Inputs.Length != 2 || !Local(a)) return false;
                x = a.Inputs[0];
                y = a.Inputs[1];
                return true;
            }

            private bool Half(int id, int value) =>
                At(id) is { Form: Form.Constant, Name: "Const", Type: "int" } a && a.Literal == value && Local(a);

            private bool Constant(int id, ulong value)
            {
                var a = At(id);
                if (a.Type != "ulong" || !Local(a)) return false;
                if (a is { Form: Form.Constant, Name: "Const", Literal: >= 0 })
                    return (ulong)a.Literal.Value == value;
                return Pair(id, "ConstU64", out int hi, out int lo) &&
                    Half(hi, unchecked((int)(value >> 32))) && Half(lo, unchecked((int)value));
            }

            private bool Shift(int id, string op, out int source) =>
                Pair(id, op, out source, out int amount) && Half(amount, 32);

            private bool Mask(int id, ulong mask, out int source) =>
                Pair(id, "BitAnd", out source, out int right) && Constant(right, mask);

            private bool Widen(int id, out int source)
            {
                var a = At(id);
                source = 0;
                if (a is not { Form: Form.Apply, Name: "CastChecked", Type: "ulong", Inputs.Length: 1 } ||
                    !Local(a)) return false;
                source = a.Inputs[0];
                return At(source).Type == root.Type;
            }

            // For B = 2^w, w <= 32, the largest product (B-1)^2 fits
            // ulong. The biased difference B+x-y is in [1, 2B-1].
            internal Word? Reduce()
            {
                if (root.Form != Form.Apply || !Local(root)) return null;
                if (root.Type == "ulong") return Wide();
                int width = Integral.Width(root.Type);
                ulong modulus = 1UL << width;
                if (root.Inputs.Length != 1 || !Mask(root.Inputs[0], modulus - 1, out int value)) return null;
                string operation = At(value).Name;
                if (operation is not ("Add" or "Sub" or "Mul") ||
                    !Pair(value, operation, out int left, out int right)) return null;
                if (operation == "Sub")
                {
                    if (!Pair(left, "Add", out int bias, out left) || !Constant(bias, modulus)) return null;
                }
                if (!Widen(left, out int a) || !Widen(right, out int b)) return null;
                return new(operation switch { "Add" => Op.Add, "Sub" => Op.Sub, _ => Op.Mul }, width, a, b);
            }

            // B = 2^32. Both limbs must come from the same two ordered
            // operands. The OR combines disjoint low and shifted high bits.
            private Word? Wide()
            {
                if (!Pair(root.Id, "BitOr", out int lowBits, out int highBits) ||
                    !Mask(lowBits, uint.MaxValue, out int low) || !Shift(highBits, "Shl", out int high)) return null;
                const ulong radix = 1UL << 32;
                string operation = At(low).Name;
                if (operation is not ("Add" or "Sub" or "Mul") ||
                    !Pair(low, operation, out int x, out int y)) return null;
                if (operation == "Sub" && (!Pair(x, "Add", out int baseLow, out x) || !Constant(baseLow, radix)))
                    return null;
                if (!Mask(x, uint.MaxValue, out int a) || !Mask(y, uint.MaxValue, out int b) ||
                    At(a).Type != "ulong" || At(b).Type != "ulong") return null;

                bool Top(int id, int input) => Shift(id, "Ushr", out int source) && source == input;
                if (operation == "Mul")
                {
                    // xy + B*(aHigh*y + x*bHigh) modulo B^2. Only
                    // the low half of each cross product contributes.
                    // The high sum is bounded by 3*(B-1).
                    if (!Pair(high, "Add", out int partial, out int second) ||
                        !Pair(partial, "Add", out int carry, out int first) || !Top(carry, low) ||
                        !Mask(first, uint.MaxValue, out int u) || !Mask(second, uint.MaxValue, out int v) ||
                        !Pair(u, "Mul", out int aHigh, out int yy) || !Top(aHigh, a) || yy != y ||
                        !Pair(v, "Mul", out int xx, out int bHigh) || xx != x || !Top(bHigh, b)) return null;
                    return new(Op.Mul, 64, a, b);
                }
                if (!Pair(high, operation, out int parts, out int adjust) ||
                    !Pair(parts, operation, out int firstHalf, out int secondHalf) || !Top(secondHalf, b)) return null;
                if (operation == "Sub")
                {
                    // The low part has bit 32 set exactly when no borrow
                    // was needed. B + aHigh - bHigh - borrow cannot underflow.
                    if (!Pair(firstHalf, "Add", out int baseHigh, out firstHalf) || !Constant(baseHigh, radix) ||
                        !Pair(adjust, "Sub", out int one, out adjust) || !Constant(one, 1)) return null;
                }
                if (!Top(firstHalf, a) || !Top(adjust, low)) return null;
                return new(operation == "Add" ? Op.Add : Op.Sub, 64, a, b);
            }
        }
    }
}
