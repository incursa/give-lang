// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // In an open declaration these are fixed, concrete scalars, not a
    // promise that a type variable can be converted to or from an integer.
    internal static bool FixedWord(string? name) => name == "long" || Monad.Computation.Integral.Extended(name);

    // A unary declaration may fill one position of an ordered pair with a
    // scalar. The other position is always its own parameter. Keep the slot
    // even when the caller supplies the same type as the fixed argument.
    private readonly record struct FixedSlot(int Index, string Type)
    {
        internal string Apply(string actual) => Index == 0 ? Type + "," + actual : actual + "," + Type;

        internal static FixedSlot? Match(string variable, string arguments, bool stringAlias = false)
        {
            int comma = arguments.IndexOf(',');
            if (comma < 0 || variable.Contains(',')) return null;
            var left = arguments[..comma];
            var right = arguments[(comma + 1)..];
            int index = left == variable ? 1 : right == variable ? 0 : -1;
            if (index < 0) return null;
            string type = index == 0 ? left : right;
            if (stringAlias && type == "string") type = "text";
            return type is "int" or "bool" or "text" || FixedWord(type) ? new(index, type) : null;
        }
    }

    private sealed partial class Analysis
    {
        private readonly record struct OpenCall(InvocationSyntax Syntax, FixedSlot? Fixed = null)
        {
            internal SyntaxToken Name => Syntax.Name;
        }

        // Pair slots use 1 and 2. Rebase the surviving one to the unary
        // variable (0), preserving the distinction between T and T[].
        private static OpenType BindSlot(OpenType shape, FixedSlot? slot)
        {
            if (slot is not { } binding) return shape;
            if (shape.Product != null) return shape with { Fixed = binding };
            if (shape.Parameter == 0) return shape;
            return new(null, shape.Parameter == 1 + binding.Index ? GiveTypes[binding.Type] : null,
                IsArray: shape.IsArray);
        }

        private static OpenType FieldType(TypeDeclarationSyntax owner, FieldSyntax field, FixedSlot? slot)
        {
            string type = field.Type.Text;
            string variables = owner.TypeParameter!.Text;
            if (AppliedType(type) is (var nested, var arguments, var sequence))
                return new(nested, IsArray: sequence, Fixed: slot ?? FixedSlot.Match(variables, arguments));
            if (type == "int") return OpenType.Integer;
            if (type == "int[]") return OpenType.Integers;
            if (type == "bool") return OpenType.Boolean;
            bool array = type.EndsWith("[]", StringComparison.Ordinal);
            if (slot == null) return array ? OpenType.Array : OpenType.Variable;
            var element = array ? type[..^2] : type;
            int parameter = PairVariables(owner.TypeParameter)[0] == element ? 1 : 2;
            return BindSlot(new(null, IsArray: array, Parameter: parameter), slot);
        }

        private static void CheckUses(OpenUse needed, string type, bool product, SyntaxToken at,
            TypeDeclarationSyntax? declaration = null)
        {
            if ((needed & OpenUse.Equality) != 0) CheckEquality(type, product, declaration?.EqualityField != null, at);
            if ((needed & OpenUse.Scalar) != 0 && product)
                throw new GenericError("GV2084", at, "Require needs a scalar type argument.");
            if ((needed & OpenUse.IntConversion) != 0) CheckIntConversion(type, product, declaration?.OrdinalField != null, at);
        }
    }
}
