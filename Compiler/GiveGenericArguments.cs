// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Parser tokens carry normalized text and a single original span.
        // A comma inside a nested application belongs to that application.
        private static string[] ArgumentsOf(string text)
        {
            int depth = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] == '<') depth++;
                else if (text[i] == '>') depth--;
                else if (text[i] == ',' && depth == 0) return [text[..i], text[(i + 1)..]];
            }
            return [text];
        }

        // Keys and labels distinguish (A_B,C) from (A,B_C). Keep the unary
        // spelling exactly for all previously admitted modules and plans.
        private static string PairLabel(string[] args) =>
            FormattableString.Invariant($"{args[0].Length}_{args[0]}_{args[1].Length}_{args[1]}");

        private string ProductSpelling(string arguments) =>
            string.Join(",", ArgumentsOf(arguments).Select(DisplayRecord));

        private static void CheckArity(string actual, SyntaxToken parameter, SyntaxToken use)
        {
            if (actual.Contains(',') != parameter.Text.Contains(','))
                throw new GenericError("GV2084", use, parameter.Text.Contains(',')
                    ? "Expected two explicit type arguments." : "Expected one explicit type argument.");
        }

        // An ordinal operation must be defined for the entire argument type.
        // In particular a convenient sample constant cannot justify narrowing.
        private static bool LosslessInt(string type) => type is "bit" or "char" || Integral.Widens(type, "int");

        private static void CheckIntConversion(string type, bool product, bool declared, SyntaxToken use)
        {
            if (product ? declared : LosslessInt(GiveTypeNames.Spelling(type))) return;
            throw new GenericError("GV2091", use,
                "This type argument needs a lossless conversion to int. Use bit, char, sbyte, byte, short, ushort, int or a record declaring ordinal(field).");
        }

        private static bool EqualityScalar(TextKind? kind) =>
            Word(kind) || kind is TextKind.Bit or TextKind.Char or TextKind.Bool or TextKind.Text;

        private static void CheckEquality(string type, bool product, bool declared, SyntaxToken use)
        {
            if (product ? declared :
                GiveTypes.TryGetValue(GiveTypeNames.Spelling(type), out var kind) && EqualityScalar(kind)) return;
            throw new GenericError("GV2089", use,
                "This type argument needs equality. Use a numeric, bit, char, bool or text value or a record declaring equality(field).");
        }
    }
}
