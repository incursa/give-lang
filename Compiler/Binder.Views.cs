// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class Binder
{
    private sealed record Field(SyntaxToken Name, TypeSymbol? Type, int Index);

    private sealed partial class Binding
    {
        private void BindFields(ImmutableArray<TypeDeclarationSyntax> declarations)
        {
            foreach (var syntax in declarations)
            {
                var owner = types[syntax.Name.Text];
                if (!owner.Aggregate || owner.Declaration != syntax.Name) continue;
                if (syntax.BaseType != null || !syntax.Requirements.IsEmpty)
                    Error("GV2006", syntax.Name, "Value contracts require the Give profile.");
                if (syntax.Fields.IsEmpty)
                {
                    Error("MS3050", syntax.Name, $"'{owner.Name}' requires at least one scalar field.");
                    continue;
                }
                foreach (var field in syntax.Fields)
                {
                    Define(field.Name, SymbolKind.Field);
                    var type = ResolveType(field.Type);
                    if (type?.Aggregate == true)
                    {
                        Error("MS3051", field.Type, "Fields must be int or nominal scalar types.");
                        // This invalid field occupies only one slot. Projecting its
                        // nested layout would index the containing record's slots.
                        type = null;
                    }
                    var item = new Field(field.Name, type, owner.Fields.Count);
                    if (!owner.ByName.TryAdd(field.Name.Text, item))
                        Error("MS3052", field.Name, $"Duplicate field '{field.Name.Text}' in '{owner.Name}'.");
                    else owner.Fields.Add(item);
                }
            }

            // Validate even unused claims. Forward references see all required members.
            foreach (var syntax in declarations)
            {
                var owner = types[syntax.Name.Text];
                if (owner.Declaration != syntax.Name) continue;
                foreach (var token in syntax.Interfaces)
                {
                    var contract = ResolveType(token);
                    if (contract == null) continue;
                    if (owner.Kind != DeclarationKind.Record || contract.Kind != DeclarationKind.Interface ||
                        !owner.Interfaces.Add(contract))
                        Error("MS3053", token, "Only records may implement an interface, once per interface.");
                    else if (Mismatch(owner, contract) is { } reason)
                        Error("MS3054", token, $"Invalid implementation of '{contract.Name}'. {reason}");
                }
            }
        }

        private static string? Mismatch(TypeSymbol actual, TypeSymbol required)
        {
            foreach (var field in required.Fields)
            {
                if (!actual.ByName.TryGetValue(field.Name.Text, out var provided))
                    return $"'{actual.Name}' is missing field '{field.Name.Text}'.";
                if (field.Type != null && provided.Type != null && provided.Type != field.Type)
                    return $"Field '{field.Name.Text}' needs '{field.Type.Name}', got '{provided.Type.Name}'.";
            }
            return null;
        }

        private sealed partial class FunctionBinder
        {
            private int nextSlot;
            private readonly Dictionary<int, string[]> slots = [];

            private string[] Allocate(SyntaxToken name, TypeSymbol type)
            {
                var names = new string[type.Fields.Count];
                for (int i = 0; i < names.Length; i++)
                {
                    string candidate;
                    do { candidate = $"__field{nextSlot++}_{type.Fields[i].Name.Text}"; } while (declarations.ContainsKey(candidate));
                    names[i] = candidate;
                }
                slots.Add(name.Span.Start, names);
                return names;
            }

            // Model record construction as independent immutable copies in one region.
            // An enclosing serial group still gates its successor on the entire region.
            private (Step Step, Value Result) Construct(SyntaxToken name, TypeSymbol type,
                ImmutableArray<ArgumentSyntax> arguments, string path, (string Name, TypeSymbol? Type)[]? computed)
            {
                var names = Allocate(name, type);
                var copies = new List<Step>();
                file.locations?[path + "/body"] = file.locations[path];
                for (int i = 0; i < arguments.Length; i++)
                {
                    var argument = arguments[i];
                    string child = $"{path}/body/{i}";
                    var input = Argument(argument, child + "/args/0", computed, i);
                    if (i >= type.Fields.Count) continue;
                    var field = type.Fields[i];
                    RequireType(argument, input.Type, field.Type, $"Field '{type.Name}.{field.Name.Text}'");
                    file.locations?[child] = argument.Span;
                    file.locations?[child + "/id"] = argument.Span;
                    copies.Add(new(names[i], "copy", [input.Name]));
                }
                return (new(name.Text, "par", Body: copies.ToArray()), new(type));
            }

            private void Project(ArgumentSyntax argument, TypeSymbol? actual, TypeSymbol expected,
                List<string> inputs, string path, string context)
            {
                if (actual == null) return;
                if (actual != expected)
                {
                    string? reason = expected.Kind switch
                    {
                        DeclarationKind.Shape => Mismatch(actual, expected),
                        DeclarationKind.Interface when actual.Interfaces.Contains(expected) => null,
                        DeclarationKind.Interface => $"'{actual.Name}' does not declare 'implements {expected.Name}'.",
                        _ => "A concrete record requires the exact declared type."
                    };
                    if (reason != null)
                    {
                        file.Error("MS3058", argument,
                            $"{context} expects '{expected.Name}', got '{actual.Name}'. {reason}");
                        return;
                    }
                }

                // A scalar or a rejected record result has no projection. Its declaration
                // was already diagnosed and will prevent emission.
                int start = Plain(argument) is { } reference
                    ? declarations[reference.Name.Text].Name.Span.Start : argument.Span.Start;
                if (!slots.TryGetValue(start, out var values)) return;
                foreach (var field in expected.Fields)
                {
                    if (!actual.ByName.TryGetValue(field.Name.Text, out var provided)) continue;
                    file.locations?[$"{path}/args/{inputs.Count}"] = argument.Span;
                    inputs.Add(values[provided.Index]);
                }
            }
        }
    }
}
