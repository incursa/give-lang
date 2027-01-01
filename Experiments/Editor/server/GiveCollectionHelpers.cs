// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Apply both substitutions to the original identifiers in one pass.
    // A replacement can itself contain commas or the other parameter name.
    private static string ApplyArgument(string type, string? variable, string? argument)
    {
        if (argument == null || variable == null) return type;
        var names = variable.Split(',');
        int split = TypeEnd(argument, 0);
        string[] arguments = split == argument.Length ? [argument] : [argument[..split], argument[(split+1)..]];
        if (names.Length != arguments.Length) return type;
        StringBuilder? result = null;
        int copied = 0;
        for (int i = 0; i < type.Length;)
        {
            if (type[i] is '<' or '>' or ',' or '[' or ']') { i++; continue; }
            int start = i;
            while (i < type.Length && type[i] is not ('<' or '>' or ',' or '[' or ']')) i++;
            if (i < type.Length && type[i] == '<') continue;
            for (int n = 0; n < names.Length; n++)
            {
                if (!type.AsSpan(start, i - start).SequenceEqual(names[n])) continue;
                (result ??= new()).Append(type, copied, start - copied).Append(arguments[n]);
                copied = i;
                break;
            }
        }
        return result?.Append(type, copied, type.Length - copied).ToString() ?? type;
    }

    private readonly HashSet<TextSpan> openProducts = [];
    private string ProductStatus(SyntaxToken name) => openProducts.Contains(name.Span) ? "open" : "closed";

    private IEnumerable<Suggestion> CollectionParameters(SyntaxToken variable)
    {
        yield return new("int", ItemKind.Class, "Integer parameter");
        foreach (var type in Tree.Root.Types.Concat(TemplateTypes()))
            if (type.TypeParameter != null && type.Kind == DeclarationKind.Record &&
                type.TypeParameter.Text.Contains(',') == variable.Text.Contains(','))
                yield return new(type.Name.Text, ItemKind.Class, $"record {type.Name.Text}<{variable.Text}>");
    }
}
