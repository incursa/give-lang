// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

/// <summary>Build independently scoped source units or reuse pinned scalar plans.
/// Resolution is relative to this manifest. No global namespace or directory scan.</summary>
internal static class ApplicationCommands
{
    private static byte[] Read(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException($"Oversize application file '{path}'.");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw new InvalidDataException("File changed while composing.");
        return data;
    }

    public static int Compose(string file, GiveTextMode textMode)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        string Resolve(string relative) => GiveApplicationManifest.Resolve(folder, relative);
        var manifest = GiveApplicationManifest.Parse(Read(file, GiveApplicationManifest.MaxBytes));

        var libraries = new Dictionary<string, GiveModule>(StringComparer.Ordinal);
        var parts = ImmutableArray.CreateBuilder<ScalarPart>();
        foreach (var part in manifest.Parts)
        {
            if (part is { Source: null, Library: null, Module: null, ModuleSha256: null, Plan: { } path, Sha256: { } pin })
            {
                var bytes = Read(Resolve(path), ScalarPlan.MaxBytes);
                if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
                    throw new InvalidDataException($"Incorrect plan pin for '{part.Name}'.");
                parts.Add(new(part.Name, ScalarPlan.Read(bytes)));
                continue;
            }
            if (part is not { Source: { } source, Plan: null, Sha256: null })
                throw new InvalidDataException("A part requires source with optional library, or a pinned plan.");
            var tree = ModuleCommands.Load(Resolve(source));
            GiveModule? library = null;
            if (part.Module != null || part.ModuleSha256 != null)
            {
                if (part is not { Module: { } module, ModuleSha256: { } digest, Library: null })
                    throw new InvalidDataException("Expected module and moduleSha256 without a source library.");
                library = GiveModule.Read(Read(Resolve(module), GiveModule.MaxBytes), digest);
            }
            else if (part.Library != null)
            {
                string name = Resolve(part.Library);
                if (!libraries.TryGetValue(name, out library))
                    libraries.Add(name, library = GiveModule.Create("Local", ModuleCommands.Load(name)));
            }
            var result = (library?.Link(tree, textMode) ?? DataCompiler.BindGive(tree, textMode)).Plan();
            foreach (var issue in result.Diagnostics)
                Console.Error.WriteLine($"{part.Name}: {library?.Format(tree, issue) ?? tree.SourceText.Format(issue)}");
            if (!result.Diagnostics.IsEmpty) return 1;
            var scalar = result.Scalar ?? throw new InvalidDataException($"'{part.Name}' requires an owned scalar plan.");
            parts.Add(library?.DescribePart(part.Name, scalar) ?? new(part.Name, scalar));
        }
        var composition = ScalarComposition.Create(parts.ToImmutable(), manifest.Entries);
        Program.WriteDocument(composition.Write(), ScalarComposition.MaxBytes);
        return 0;
    }
}
