// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Source spelling -> ordinary private layout key. Never resolve a raw
        // source identifier as a generated product or its implicit result type.
        private readonly Dictionary<string, string> closedRecords = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TypeDeclarationSyntax> recordTemplates = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Template, string Element), string> generatedRecords = [];
        private readonly Dictionary<string, (string Template, string Element)> appliedRecords = new(StringComparer.Ordinal);

        private readonly Dictionary<string, string> recordSpelling = new(StringComparer.Ordinal);

        private string DisplayRecord(string name) => recordSpelling.GetValueOrDefault(name, name);

        // Closed record syntax has a file-local grammar. Namespace-private
        // type names still share one collision domain across all files.
        private int[]? recordFileStarts;
        private HashSet<string>? privateRows;
        private HashSet<string>? privateApplications;
        private IReadOnlyList<GiveModule.ArraySource>? arraySources;

        internal void SetArraySources(List<GiveModule.ArraySource> sources)
        {
            recordFileStarts = [.. sources.Select(s => s.Start)];
            arraySources = sources;
        }

        private bool ForeignRecord(TextSpan use, TextSpan declaration) => arraySources != null &&
            arraySources[RecordFile(use)].Owner != arraySources[RecordFile(declaration)].Owner;

        // A closed type belongs to its consumer for layout and validation.
        // Private representation access stays with the declaring library.
        private readonly Dictionary<string, string> representationOwners = new(StringComparer.Ordinal);

        private bool CanOpen(string product, Definition caller) =>
            !representationOwners.TryGetValue(product, out var owner) ||
            caller.LexicalSyntax.TemplateOwner == owner;

        private void CheckRepresentation(TypeDeclarationSyntax type, FunctionSyntax helper, SyntaxToken at)
        {
            if (templateScope.OwnerOf(type.Name.Text) is { } library && templateScope.OwnerOf(helper.Name.Text) != library)
                throw new GenericError("GV2090", at, $"Representation of '{type.Name.Text}' is private to '{library}'.");
        }
        private GiveTemplates templateScope = GiveTemplates.None;
        private readonly HashSet<string> importedRecords = new(StringComparer.Ordinal);
        private ImmutableHashSet<string> importedElements = ImmutableHashSet<string>.Empty;
        private readonly HashSet<string> importedNames = new(StringComparer.Ordinal);

        private CompilationUnitSyntax ClosePackageRecords(GiveUnit unit,
            GivePackage.Export[] imports, GivePackage.RecordExport[] types)
        {
            templateScope = unit.Templates;
            if (!unit.Hooks.IsEmpty)
            {
                // Preserve the location of a local template declaration. An
                // imported template has no source span in the consumer.
                var local = unit.Root.Types.FirstOrDefault(t =>
                    t.TypeParameter != null && !templateScope.Records.Contains(t.Name.Text));
                if (local != null || unit.Hooks.Any(h => !h.PlainRead))
                {
                    Error("GV2085", local?.Name.Span ?? unit.Hooks[0].Signature.Name.Span, GiveHook.StorageConflict);
                    return unit.Root;
                }
            }
            if (!unit.Parts.IsEmpty)
            {
                int offset = 0;
                recordFileStarts = new int[unit.Parts.Length];
                for (int i = 0; i < unit.Parts.Length; i++)
                {
                    recordFileStarts[i] = offset;
                    offset += unit.Parts[i].Source.Text.Length + 1;
                }
            }
            foreach (var type in types) importedRecords.Add(type.Type.Name.Text);
            foreach (var import in imports)
            {
                importedNames.Add(import.Signature.Name.Text);
                if (!import.Scalar) continue;
                foreach (var token in import.Signature.ParameterTypes.Append(import.Signature.ReturnType!))
                    if (token.Text.StartsWith("record.", StringComparison.Ordinal))
                        foreach (var port in RecordLayout.Ports(token.Text)) importedRecords.Add(port.Layout.Name);
            }
            importedNames.UnionWith(importedRecords);
            // Package layouts close before the ordinary signature pass.
            // Resolve contextual string in open pair slots while all the
            // declarations in the consuming namespace are still visible.
            var root = unit.Root.RequiresRecordSyntax
                ? GiveTypeNames.Canonical(unit.Root, importedRecords.Contains("string")) : BindingForms(unit.Root);
            if (arrayOwners.Count != 0 && root.RecordSourceNames == null)
                root = root with { RecordSourceNames = unit.Files.SelectMany(f => f.Identifiers).ToImmutableHashSet(StringComparer.Ordinal) };
            return CloseRecords(root, unit.Name, probe => probe.BindUnit(unit, imports, types, out _, out _),
                scalarElementsOnly: !unit.Hooks.IsEmpty);
        }

        private int RecordFile(TextSpan span)
        {
            int index = Array.BinarySearch(recordFileStarts!, span.Start);
            return index >= 0 ? index : ~index - 1;
        }

        // Check resolved edges before compaction, including unused constants
        // and helper calls where the product type was inferred at the caller.
        private void CheckRecordCalls(List<Definition> definitions)
        {
            var products = closedRecords.Values.ToHashSet(StringComparer.Ordinal);
            if (privateRows != null) products.UnionWith(privateRows);
            // A private array belongs to its namespace. Only a record
            // application (including one inside a row) needs its original file.
            bool FileLocal(string type) => products.Contains(type) &&
                (!arrays.TryGetValue(type, out var array) || array.ContainsTemplate);
            var restricted = definitions.Where(f => products.Contains(f.Syntax.ReturnType?.Text ?? "") ||
                f.Syntax.ParameterTypes.Any(p => products.Contains(p.Text)))
                .ToDictionary(f => f, f => FileLocal(f.Syntax.ReturnType?.Text ?? "") ||
                    f.Syntax.ParameterTypes.Any(p => FileLocal(p.Text)));
            foreach (var fn in definitions)
            foreach (var step in fn.Steps)
                if (step.Target is { } target && target.Syntax.ClosedType == null &&
                    restricted.TryGetValue(target, out bool local) &&
                    RecordFile(step.Span) != RecordFile(target.Syntax.Name.Span) &&
                    (local || ForeignRecord(step.Span, target.Syntax.Name.Span)))
                    Error("GV2084", step.Span, "A private record application on a signature requires its declaring file.");
        }

        private CompilationUnitSyntax CloseRecords(CompilationUnitSyntax root, string? owner, Action<Analysis>? bindUnit = null,
            bool scalarElementsOnly = false)
        {
            if (arraysPrepared || !root.UsesGenericRecords && !root.UsesArrays && arrayOwners.Count == 0) return root;
            if (root.RecordSourceNames == null || root.UsesArrays && (OriginalLayout || textMode != GiveTextMode.Inline))
            {
                Error("GV2085", root.Span, "Generic records and arrays require current Give source and inline text.");
                return root;
            }
            arraysPrepared = true;
            try { return SpecializeRecords(root, owner, bindUnit, scalarElementsOnly); }
            catch (GenericError e) { errors.Add(e.Issue); return root; }
        }

        private CompilationUnitSyntax SpecializeRecords(CompilationUnitSyntax root, string? owner, Action<Analysis>? bindUnit,
            bool scalarElementsOnly)
        {
            var templates = recordTemplates;
            var typeNames = root.Types.Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            var declarations = new Dictionary<string, TextSpan>(StringComparer.Ordinal);
            if (arraySources != null)
                foreach (var type in root.Types) declarations.TryAdd(type.Name.Text, type.Name.Span);
            var names = root.Functions.Select(f => f.Name.Text).Concat(root.Types
                .Where(t => t.TypeParameter == null).Select(t => t.Name.Text)).ToHashSet(StringComparer.Ordinal);
            var concrete = root.Types.Where(t => t.Kind == DeclarationKind.Record && t.TypeParameter == null)
                .Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            bool Reserved(string name) => name is "Self" or "string" or "main" || name.Length > MaxPublicNameLength ||
                names.Contains(name) || importedNames.Contains(name) || GiveTypes.ContainsKey(name) || IsOperation(name) || ScalarOutcomes.ContainsKey(name);

            // Even an unused declaration must be well formed with T abstract.
            foreach (var type in root.Types)
            {
                if (type.TypeParameter is not { } parameter) continue;
                string name = type.Name.Text;
                if (OriginalLayout || root.RecordSourceNames == null)
                    throw new GenericError("GV2085", type.Name, "Generic records need a current Give source application or package.");
                if (Reserved(name) || !templates.TryAdd(name, type))
                    throw new GenericError("GV2085", type.Name, "Conflicting or reserved generic record name.");
                if (type.Kind != DeclarationKind.Record || type.BaseType != null || !type.Interfaces.IsEmpty ||
                    !type.Requirements.IsEmpty || !type.Members.IsEmpty || !type.Operations.IsEmpty ||
                    !type.Overrides.IsEmpty || !type.Methods.IsEmpty || type.Fields.IsEmpty || type.Fields.Length > RecordLeaves)
                    throw new GenericError("GV2085", type.Name, "Expected a private, data-only generic record.");
                var variables = ArgumentsOf(parameter.Text);
                if (variables is [var first, var second] && first == second)
                    throw new GenericError("GV2085", parameter, "Expected distinct type parameters.");
                var fields = new HashSet<string>(StringComparer.Ordinal);
                bool usesParameter = false;
                foreach (var field in type.Fields)
                {
                    if (variables.Any(v => field.Type.Text == v || field.Type.Text == v + "[]") ||
                        field.Type.Text.Contains('<'))
                        usesParameter = true;
                    else if (field.Type.Text is not ("int" or "int[]") &&
                        !(variables.Length == 1 && field.Type.Text == "bool"))
                        throw new GenericError("GV2085", field.Type, variables.Length == 1
                            ? "Use a type parameter, its array, int, int[] or bool as a field type."
                            : "Use a type parameter, an array of it, int or int[] as a field type.");
                    if (!fields.Add(field.Name.Text) || field.Name.Text.Length > MaxPublicNameLength)
                        throw new GenericError("GV2085", field.Name, "Expected distinct field names within the record label limit.");
                }
                if (variables.Length == 1 && !usesParameter)
                    throw new GenericError("GV2085", type.Fields[0].Type, "Use the record's type parameter in at least one field.");
            }
            foreach (var type in templates.Values)
                if (ArgumentsOf(type.TypeParameter!.Text).Any(v => Reserved(v) || templates.ContainsKey(v)))
                    throw new GenericError("GV2085", type.TypeParameter, "Expected a fresh record type parameter.");

            if (root.RequiresRecordSyntax) CheckNestedFields();

            Dictionary<string, int>? restricted = null;
            if (recordFileStarts != null && (privateRows = templateScope.PrivateRows(root)) != null)
            {
                restricted = new(StringComparer.Ordinal);
                foreach (var type in root.Types)
                    if (privateRows.Contains(type.Name.Text))
                        restricted.TryAdd(type.Name.Text, RecordFile(type.Name.Span));
            }
            void CheckOwner(string name, SyntaxToken at)
            {
                if (restricted != null && restricted.TryGetValue(name, out int file) && file != RecordFile(at.Span))
                    throw new GenericError("GV2084", at, "A record containing a private record application requires its declaring file.");
            }
            var products = root.Types.Where(t => t.TypeParameter == null).ToList();
            var generated = generatedRecords;
            var occupied = root.RecordSourceNames!.ToBuilder();
            occupied.UnionWith(importedNames);
            var pending = new Dictionary<string, (string Element, SyntaxToken Token)>(StringComparer.Ordinal);
            string Fresh(string stem, SyntaxToken at)
            {
                string id = stem;
                for (int suffix = 1; occupied.Contains(id) || occupied.Contains(id + "Result"); suffix++)
                    id = stem + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (id.Length > MaxPublicNameLength)
                    throw new GenericError("GV2084", at, "Private record layout exceeds the label limit.");
                occupied.Add(id);
                occupied.Add(id + "Result");
                return id;
            }
            string ArrayOf(string element, SyntaxToken at)
            {
                // Check every use, including a reference to an array already
                // interned while binding its owner's private implementation.
                if (declarations.TryGetValue(element, out var span) && ForeignRecord(at.Span, span))
                    throw new GenericError("GV2084", at, $"Imported record '{element}' cannot be a private type argument here. Project an owned field first.");
                if (arrayByElement.TryGetValue(element, out var known)) return known;
                string id = Fresh("Array_" + GiveTypeNames.Spelling(element), at);
                pending.Add(id, (element, at));
                arrayByElement.Add(element, id);
                recordSpelling.Add(id, DisplayRecord(GiveTypeNames.Spelling(element)) + "[]");
                return id;
            }
            // A forwarding caller may never spell T[] itself. Materialize
            // the same nominal column layout in every participating body.
            foreach (var element in arrayOwners.Keys)
            {
                var at = arraySites[element];
                if (ArrayOf(element, at) != "Array_" + element)
                    throw new GenericError("GV4011", at, $"Conflicting array layout for '{element}[]'.");
            }
            string Leaf(string spelling, SyntaxToken at)
            {
                CheckOwner(spelling, at);
                if (concrete.Contains(spelling) &&
                    !(declarations.TryGetValue(spelling, out var declared) && ForeignRecord(at.Span, declared)))
                {
                    if (IsOperation(spelling))
                        throw new GenericError("GV2004", root.Types.First(t => t.Name.Text == spelling).Name,
                            "Expected a fresh record name.");
                    return spelling;
                }
                // Retain the declared spelling through substitution.
                // The field binder then picks up this exact record's unit.
                if (importedElements.Contains(spelling))
                {
                    UsesImportedElements = true;
                    return spelling;
                }
                if (importedRecords.Contains(spelling) || concrete.Contains(spelling))
                    throw new GenericError("GV2084", at, $"Imported record '{spelling}' cannot be a private type argument here. Project an owned field first.");
                string leaf = spelling == "string" ? "text" : spelling;
                if (!typeNames.Contains(spelling) && GiveTypes.TryGetValue(GiveTypeNames.Spelling(leaf), out var kind) && OwnedScalar(kind))
                    return leaf;
                throw new GenericError("GV2084", at, "Expected an owned scalar or a concrete local record.");
            }

            // Read the normalized type token once. Resolve a child before its
            // enclosing product without repeatedly splitting the entire suffix.
            string Resolve(string spelling, SyntaxToken at)
            {
                var parents = new Stack<(int Start, int Angle, string? First)>();
                int position = 0;
                while (true)
                {
                    int start = position;
                    while (position < spelling.Length && spelling[position] is not ('<' or '>' or ',' or '['))
                        position++;
                    if (position == start) throw InvalidType();
                    if (position < spelling.Length && spelling[position] == '<')
                    {
                        parents.Push((start, position++, null));
                        continue;
                    }

                    string value = Leaf(spelling[start..position], at);
                    while (true)
                    {
                        while (spelling.AsSpan(position).StartsWith("[]", StringComparison.Ordinal))
                        {
                            position += 2;
                            value = closedRecords[spelling[start..position]] = ArrayOf(value, at);
                        }
                        if (position == spelling.Length && parents.Count == 0) return value;
                        if (position == spelling.Length || !parents.TryPop(out var parent)) throw InvalidType();
                        char delimiter = spelling[position++];
                        if (delimiter == ',' && parent.First == null)
                        {
                            parents.Push((parent.Start, parent.Angle, value));
                            break;
                        }
                        if (delimiter != '>') throw InvalidType();
                        start = parent.Start;
                        string name = spelling[start..parent.Angle];
                        string element = parent.First == null ? value : parent.First + "," + value;
                        string application = spelling[start..position];
                        value = closedRecords[application] = Apply(name, element, at, application).Run();
                    }
                }

                GenericError InvalidType() => new("GV2084", at, "Expected a complete record type application.");
            }

            async Traversal<string> Apply(string name, string element, SyntaxToken at, string? spelling = null)
            {
                if (name == "[]") return ArrayOf(element, at);
                if (!templates.TryGetValue(name, out var template))
                    throw new GenericError("GV2084", at, $"Unknown private record template '{name}'.");
                if (recordFileStarts != null && !templateScope.Records.Contains(name) &&
                    RecordFile(at.Span) != RecordFile(template.Name.Span))
                    throw new GenericError("GV2084", at, $"Use private record template '{name}' in its declaring file.");
                if (!generated.TryGetValue((name, element), out string? id))
                {
                    CheckArity(element, template.TypeParameter!, at);
                    var variables = ArgumentsOf(template.TypeParameter!.Text);
                    var types = ArgumentsOf(element);
                    id = Fresh(types.Length == 1 ? $"G{name.Length}_{name}_{element}" :
                        $"GP{name.Length}_{name}_{PairLabel(types)}", at);
                    generated.Add((name, element), id);
                    appliedRecords.Add(id, (name, element));
                    // Every argument has already been resolved. A slot can
                    // carry file ownership even when no field stores it.
                    if (recordFileStarts != null && (!templateScope.Records.Contains(name) ||
                        types.Any(t => privateApplications?.Contains(t) == true || privateRows?.Contains(t) == true)))
                        (privateApplications ??= new(StringComparer.Ordinal)).Add(id);
                    if (template.Fields.Any(p => p.IsPrivate) && templateScope.OwnerOf(name) is { } library)
                        representationOwners.Add(id, library);
                    recordSpelling.Add(id, spelling ?? $"{name}<{ProductSpelling(element)}>");
                    // Reserve labels in source order, then finish child layouts
                    // before emitting their parent. The field owns the use even
                    // when the remaining variable is a caller-local record.
                    var fields = ImmutableArray.CreateBuilder<FieldSyntax>(template.Fields.Length);
                    foreach (var field in template.Fields)
                    {
                        string actual;
                        if (AppliedType(field.Type.Text) is (var nested, var arguments, var sequence))
                        {
                            var slot = FixedSlot.Match(template.TypeParameter!.Text, arguments);
                            string product = await Apply(nested, slot?.Apply(element) ?? element, field.Type);
                            actual = sequence ? ArrayOf(product, at) : product;
                        }
                        else
                        {
                            bool array = field.Type.Text.EndsWith("[]", StringComparison.Ordinal);
                            string variable = array ? field.Type.Text[..^2] : field.Type.Text;
                            actual = variable is "int" or "bool" ? variable : types[Array.IndexOf(variables, variable)];
                            if (array) actual = ArrayOf(actual, at);
                        }
                        fields.Add(field with { Type = field.Type with { Text = actual } });
                    }
                    products.Add(template with
                    {
                        Name = template.Name with { Text = id }, TypeParameter = null,
                        Fields = fields.MoveToImmutable()
                    });
                }
                return id;
            }

            SyntaxToken Port(SyntaxToken type)
            {
                CheckOwner(type.Text, type);
                return type.Text.Contains('<') || type.Text.EndsWith("[]", StringComparison.Ordinal)
                    ? type with { Text = Resolve(type.Text, type) } : type;
            }
            FunctionSyntax Close(FunctionSyntax f) => f.TypeParameter != null ? f : f with
            {
                ReturnType = f.ReturnType == null ? null : Port(f.ReturnType),
                ParameterTypes = [.. f.ParameterTypes.Select(Port)]
            };
            int count = products.Count;
            for (int i = 0; i < count; ++i)
            {
                var type = products[i];
                products[i] = type with
                {
                    Fields = [.. type.Fields.Select(f => f with { Type = Port(f.Type) })],
                    Members = [.. type.Members.Select(Close)]
                };
            }
            var functions = root.Functions.Select(Close).ToImmutableArray();
            var ordinary = root with { Functions = [.. functions.Where(f => f.TypeParameter == null)] };
            foreach (var binding in ordinary.DescendantNodes().OfType<LetSyntax>())
                if (binding.DeclaredType != null) Port(binding.DeclaredType);
            foreach (var lambda in ordinary.DescendantNodes().OfType<LambdaSyntax>())
                foreach (var parameter in lambda.ParameterTypes) Port(parameter);
            foreach (var call in ordinary.DescendantNodes().OfType<InvocationSyntax>())
            {
                CheckOwner(call.Name.Text, call.Name);
                if (call.Name.Text.EndsWith("[]", StringComparison.Ordinal)) Port(call.Name);
                if (call.TypeArgument is not { } argument) continue;
                if (templates.ContainsKey(call.Name.Text)) Resolve($"{call.Name.Text}<{argument.Text}>", argument);
                else
                    foreach (string part in ArgumentsOf(argument.Text))
                        if (part.Contains('<') || importedRecords.Contains(part) || privateRows?.Contains(part) == true) Resolve(part, argument);
            }
            // A specialized signature or body can be the only source of a
            // closed layout. Register those products before collecting owners.
            var result = root with { Types = [.. products], Functions = functions };
            if (result.UsesClosedGenerics)
            {
                DiscoverLayouts(root, BindProbe);
                result = Specialize(result, owner, ApplyOpen);
            }
            if (pending.Count != 0) DeclareArrays(pending, products, root, result, BindProbe, scalarElementsOnly);
            return result with { Types = [.. products] };

            void BindProbe(Analysis probe)
            {
                probe.layoutRequests = layoutRequests;
                if (bindUnit != null) bindUnit(probe);
                else
                {
                    var syntax = probe.CloseGenerics(root, owner);
                    if (probe.errors.Count == 0) probe.CheckFunctions(syntax);
                }
            }

            string ApplyOpen(string name, string element, SyntaxToken at)
            {
                string id = Apply(name, element, at).Run();
                if (name != "[]") closedRecords.TryAdd($"{name}<{ProductSpelling(element)}>", id);
                return id;
            }
        }
    }
}
