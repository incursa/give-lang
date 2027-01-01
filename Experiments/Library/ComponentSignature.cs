// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;

namespace Monad.Library;

// A snapshot describes the public value shape. Never bind, compile or
// execute anything in that file. Walk only the current compiler's finite
// type graph. The CLI inspection format preserves declaration order.
internal sealed class ComponentSignature(JsonElement saved, GiveComponentSources sites)
{
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);

    private readonly record struct Site(SourceText File, TextSpan Span, bool Pinned = false)
    {
        [DoesNotReturn]
        public void Fail(string reason)
        {
            var issue = new Diagnostic("GV2140", reason, Span);
            throw new InvalidDataException((Pinned ? "Pinned source " : "") + File.Format(issue));
        }
    }

    public void Check(GiveComponent<object, object> current)
    {
        var entry = new Site(sites.Source, sites.Entry.Name.Span);
        var input = new Site(sites.Source, sites.Entry.ParameterTypes[0].Span);
        var output = new Site(sites.Source, sites.Entry.ReturnType!.Span);
        RequireObject(saved, 4);
        Match(Property(saved, "entry"), current.Name, "entry", entry);
        Match(Property(saved, "input"), current.Input.Name, "input", input);
        Match(Property(saved, "output"), current.Output.Name, "output", output);
        var types = Property(saved, "types");
        RequireObject(types);
        Visit(current.Input, input, types);
        Visit(current.Output, output, types);
        if (seen.Count != types.GetPropertyCount())
            entry.Fail("The saved component signature contains unreachable types.");
    }

    private void Visit(ComponentType type, Site use, JsonElement types)
    {
        if (type.Scalar || !seen.Add(type.Name)) return;
        if (!types.TryGetProperty(type.Name, out var spec))
            use.Fail($"The saved component signature is missing type '{type.Name}'.");
        if (type.Element is { } child)
        {
            RequireObject(spec, 2);
            Match(Property(spec, "element"), child.Name, $"{type.Name} element", use);
            // Report a changed field before any change to the derived capacity.
            Visit(child, use, types);
            var size = Property(spec, "capacity");
            if (size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out int capacity)) throw Invalid();
            if (capacity != type.Capacity)
                use.Fail($"For '{type.Name}' expected capacity {capacity}, found {type.Capacity}.");
            return;
        }

        var origin = sites.Types[type.Name];
        var declaration = origin.Declaration;
        Site At(SyntaxToken token) => new(origin.Source, token.Span, origin.Pinned);
        var owner = At(declaration.Name);
        RequireObject(spec, 1);
        if (!type.IsUnion)
        {
            if (!spec.TryGetProperty("fields", out var fields))
                owner.Fail($"Expected record fields for '{type.Name}' in the saved component signature.");
            Fields(type.Name, fields, type.Fields, declaration.Fields, owner);
            return;
        }

        if (!spec.TryGetProperty("cases", out var cases))
            owner.Fail($"Expected union cases for '{type.Name}' in the saved component signature.");
        RequireObject(cases);
        var previous = cases.EnumerateObject();
        for (int i = 0; i < type.Cases.Length; i++)
        {
            var alternative = type.Cases[i];
            var syntax = declaration.Cases[i];
            var site = At(syntax.Name);
            Next(ref previous, type.Name, "case", i, alternative.Name, site);
            Fields(type.Name + "." + alternative.Name, previous.Current.Value,
                alternative.Fields, syntax.Parameters, site);
        }
        if (previous.MoveNext())
            owner.Fail($"Missing case {Display(previous.Current.Name)} on '{type.Name}'.");

        void Fields(string name, JsonElement savedFields,
            ImmutableArray<(string Name, ComponentType Type)> current,
            ImmutableArray<FieldSyntax> syntax, Site container)
        {
            RequireObject(savedFields);
            var before = savedFields.EnumerateObject();
            for (int i = 0; i < current.Length; i++)
            {
                var (member, field) = current[i];
                Next(ref before, name, "field", i, member, At(syntax[i].Name));
                var location = At(syntax[i].Type);
                Match(before.Current.Value, field.Name, name + "." + member, location);
                Visit(field, location, types);
            }
            if (before.MoveNext())
                container.Fail($"Missing field {Display(before.Current.Name)} on '{name}'.");
        }
    }

    private static void Next(ref JsonElement.ObjectEnumerator before, string type, string role, int index,
        string current, Site site)
    {
        if (!before.MoveNext()) site.Fail($"Unexpected {role} '{current}' on '{type}'.");
        if (!before.Current.NameEquals(current))
            site.Fail($"At {role} {index + 1} of '{type}' expected {Display(before.Current.Name)}, found '{current}'.");
    }

    private static void Match(JsonElement savedName, string current, string subject, Site site)
    {
        if (savedName.ValueKind != JsonValueKind.String) throw Invalid();
        if (!savedName.ValueEquals(current))
            site.Fail($"For {subject} expected {Display(savedName.GetString()!)}, found '{current}'.");
    }

    private static string Display(string name) =>
        JsonSerializer.Serialize(name.Length > 120 ? name[..120] + "..." : name);

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw Invalid();

    private static void RequireObject(JsonElement value, int? count = null)
    {
        if (value.ValueKind != JsonValueKind.Object || count is int size && value.GetPropertyCount() != size)
            throw Invalid();
    }

    private static InvalidDataException Invalid() =>
        new("Expected a saved component signature from give inspect --component.");
}
