// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.MapExecution;

namespace Monad.Compiler;

/// <summary>Original declaration and local UTF-16 coordinates. A pinned
/// source is the file inside the verified module, with a virtual path.</summary>
public sealed record GiveComponentTypeSource(SourceText Source, TypeDeclarationSyntax Declaration, bool Pinned);

/// <summary>Only the declarations reachable from one component signature.
/// Reading a location requires no second compilation or invocation.</summary>
public sealed record GiveComponentSources(SourceText Source, FunctionSyntax Entry,
    ImmutableDictionary<string, GiveComponentTypeSource> Types);

public sealed partial class GivePackage
{
    private GiveComponentSources LocateComponent(string name, SourceText selected, ComponentType input,
        ComponentType output, CancellationToken cancellation)
    {
        int dot = name.LastIndexOf('.');
        var caller = units[name[..dot]].Syntax.Files.Single(f => ReferenceEquals(f.Source, selected));
        var entry = caller.Root.Functions.Single(f => f.Name.Text == name[(dot + 1)..]);
        var types = ImmutableDictionary.CreateBuilder<string, GiveComponentTypeSource>(StringComparer.Ordinal);
        foreach (var part in input.Types().Concat(output.Types()))
        {
            cancellation.ThrowIfCancellationRequested();
            if (part.Scalar || part.Element != null || types.ContainsKey(part.Name)) continue;
            int split = part.Name.LastIndexOf('.');
            var owner = units[part.Name[..split]];
            string local = part.Name[(split + 1)..];
            // Match both the defining namespace and the original declaring
            // file. Merged binding offsets are never file offsets.
            var file = owner.Syntax.Files.Single(f => f.Public.Contains(local) &&
                f.Root.Types.Any(t => t.Name.Text == local));
            types.Add(part.Name, new(file.Source, file.Root.Types.Single(t => t.Name.Text == local), owner.Pinned));
        }
        return new(selected, entry, types.ToImmutable());
    }
}
