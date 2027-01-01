// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Computation;

namespace Monad.Compiler;

public sealed partial class GiveModule
{
    private const string ReadSchema = "give.module.v35";
    private const string ReadDependencySchema = "give.module.v36";
    internal const string ReadRequirement =
        "GV2129: Libraries with read hooks require a current retained package and explicit host bindings.";

    // The declaration surface is a conservative inventory. Entry requirements
    // and demand still come from binding the selected application. No binding,
    // provider, response or choice of local host is serialized here.
    private ImmutableArray<HostRequirement> Reads { get; init; } = [];
    internal bool RequiresReadBindings => !Reads.IsEmpty;

    private static ImmutableArray<HostRequirement> DeclaredReads(
        ImmutableArray<GiveUnit> units, ImmutableArray<GiveModule> imports,
        ImmutableArray<GiveModuleDependency> dependencies)
    {
        if (units.All(u => u.Hooks.IsEmpty) && imports.All(m => !m.RequiresReadBindings))
            return [];

        // RequireClosure already verified that each namespace has one exact
        // owner. A diamond reaches the same declaration along multiple paths.
        var reads = new SortedDictionary<string, HostRequirement>(StringComparer.Ordinal);
        foreach (var module in imports)
            foreach (var read in module.Reads)
                reads.TryAdd(read.Name, read);

        var nominal = units.SelectMany(u => u.Root.Types)
            .Where(t => t.Kind != DeclarationKind.Static)
            .Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var module in imports)
            if (dependencies.Any(d => d.Name == module.Name))
                foreach (var type in module.scoped!.Root.Types)
                    if (module.scoped.Public.Contains(type.Name.Text))
                        nominal.Add(type.Name.Text);

        string Port(SyntaxToken token)
        {
            // Resolve contextual primitive names in the declaring namespace,
            // before a consumer can introduce a record with the same name.
            string type = token.Text;
            if (!nominal.Contains(type))
            {
                if (type == "string") return "text";
                if (type is "bool" or "int" or "long" or "text" or "bytes" or "lines" ||
                    GiveTypeNames.Extended(type)) return type;
            }
            throw new InvalidDataException($"GV4002: Read hook port '{type}' must be an owned scalar.");
        }

        foreach (var unit in units)
            foreach (var hook in unit.Hooks)
            {
                var f = hook.Signature;
                string name = $"host.{unit.Name}.{f.Name.Text}";
                if (!hook.PlainRead)
                    throw new InvalidDataException("GV4003: A library can declare read hooks only. Keep ordered hooks in the application.");
                if (!EntryRegistry.Qualified(name) ||
                    !reads.TryAdd(name, new(name, [.. f.ParameterTypes.Select(Port)], Port(f.ReturnType!), Effect.Read)))
                    throw new InvalidDataException($"Invalid or duplicate library read '{name}'.");
            }
        if (reads.Count > 1024) throw new InvalidDataException("Too many library read requirements.");
        return [.. reads.Values];
    }

    private void WriteReads(Utf8JsonWriter writer)
    {
        writer.WritePropertyName("reads");
        JsonSerializer.Serialize(writer, Reads.Select(r => new
        {
            name = r.Name, inputs = r.Inputs, output = r.Output, effect = "read"
        }));
    }
}
