// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class CallInference
    {
        private (string Left, string Right)? ClosedPair(string text)
        {
            int comma = text.IndexOf(',');
            if (comma <= 0 || Closed(text[..comma]) is not { } left ||
                Closed(text[(comma + 1)..]) is not { } right) return null;
            return (left, right);
        }

        private string? PairPrefix(string formal, string variables)
        {
            int open = formal.IndexOf('<');
            if (open <= 0 || formal[(open + 1)..] != variables + ">" ||
                !products.TryGetValue(formal[..open], out var product) ||
                !product.Type.TypeParameter!.Text.Contains(',')) return null;
            return formal[..(open + 1)];
        }

        private string? MatchPair(FunctionSyntax helper, string?[] inputs)
        {
            string variables = helper.TypeParameter!.Text;
            if (variables.Split(',') is not [var first, var second] || first == second) return null;
            string? left = null, right = null;

            static bool Agree(ref string? slot, string? candidate)
            {
                if (candidate == null || slot != null && slot != candidate) return false;
                slot = candidate;
                return true;
            }

            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] is not { } source) return null;
                string formal = helper.ParameterTypes[i].Text;
                if (formal is "int" or "int[]" or "bool" || FixedWord(formal))
                {
                    if (formal != source) return null;
                    continue;
                }
                if (!MatchArray(ref formal, ref source)) return null;
                if (PairPrefix(formal, variables) is { } prefix)
                {
                    if (!source.StartsWith(prefix, StringComparison.Ordinal) || !source.EndsWith('>') ||
                        ClosedPair(source[prefix.Length..^1]) is not { } pair ||
                        !Agree(ref left, pair.Left) || !Agree(ref right, pair.Right)) return null;
                }
                else
                {
                    if (formal == first)
                    {
                        if (!Agree(ref left, Closed(source))) return null;
                    }
                    else if (formal != second || !Agree(ref right, Closed(source))) return null;
                }
            }
            return left != null && right != null ? left + "," + right : null;
        }

        // Results and projected fields close over their own declaration's
        // ordered slots, independent of the caller's variable names.
        private string? PairMember(string? member, string variables, string arguments)
        {
            if (member == null || ClosedPair(arguments) is not { } pair ||
                variables.Split(',') is not [var first, var second] || first == second) return null;
            if (member is "int" or "int[]" or "bool" || FixedWord(member)) return member;
            string? element = Element(member);
            string slot = element ?? member;
            string? type = slot == first ? pair.Left : slot == second ? pair.Right :
                PairPrefix(slot, variables) is { } prefix ? prefix + pair.Left + "," + pair.Right + ">" : null;
            return type == null || element == null ? type : type + "[]";
        }

        private string RelocatedArgument(string actual)
        {
            if (hidden == null) return actual;
            string Label(string name) => OwnedRecord(name) != null && hidden.TryGetValue(name, out var alias)
                ? alias : name;
            int comma = actual.IndexOf(',');
            return comma < 0 ? Label(actual) : Label(actual[..comma]) + "," + Label(actual[(comma + 1)..]);
        }
    }
}
