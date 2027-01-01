// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Monad.Compiler;

/// <summary>One direct namespace dependency and the digest of its original artifact.</summary>
public sealed record GiveModuleDependency(string Name, string Sha256);

public sealed partial class GiveModule
{
    private const string DependencySchema = "give.module.v22";
    private const string OwnerDependencySchema = "give.module.v37";
    private const string ArrayOwnerSchema = "give.module.v38";
    internal const string OwnerRequirement =
        "GV2130: Use pure libraries and a retained scalar entry for imported record elements. " +
        "Only the editable application can declare reads.";

    // The version selects the lexical permissions for replay. The reader
    // separately derives the minimum required version from all bound bodies.
    private static ImportedStorage StorageFor(string? schema) => schema switch
    {
        OwnerDependencySchema => ImportedStorage.Fields,
        ArrayOwnerSchema => ImportedStorage.Arrays,
        RecordArraySchema or RecordArrayDependencySchema => ImportedStorage.RecordArrays,
        ArrayFieldSchema or ArrayFieldDependencySchema => ImportedStorage.StructuredArrays,
        NestedArraySchema or NestedArrayDependencySchema => ImportedStorage.NestedArrays,
        _ => ImportedStorage.None
    };
    private ImportedStorage OwnerProfile { get; init; }
    internal bool RequiresOwnerBindings => OwnerProfile != ImportedStorage.None;

    /// <summary>Only direct imports, sorted by ordinal namespace name.</summary>
    public ImmutableArray<GiveModuleDependency> Dependencies { get; private init; } = [];

    // Versions prior to canonical documents may admit alternate JSON spacing.
    // The caller pinned the actual input bytes, even when Write normalizes them.
    private string? originalPin;
    private string Pin => originalPin ??= Convert.ToHexStringLower(SHA256.HashData(Write()));

    /// <summary>Build one source namespace against the exact supplied closure.
    /// No dependency files, source paths or executable callbacks are discovered.</summary>
    public static GiveModule CreateWithImports(string name, ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> modules, GiveConstantLimits limits, CancellationToken cancellation = default)
    {
        var build = new ConstantBuild(limits, cancellation);
        if (modules.IsDefaultOrEmpty || modules.Length > 62 || modules.Any(m => m?.scoped == null))
            throw new InvalidDataException("Expected 1..62 scoped dependencies plus the module being built.");
        var module = CreateCore(name, sources, build, imports: modules);
        var owners = GivePackage.CheckLibraries([.. modules, module], build, out var nested);
        if (!owners.TryGetValue(name, out var profile))
            return module.WithStorage(ImportedStorage.None, nested.Contains(name));
        if (module.DeclaresEquality &&
            (profile < ImportedStorage.RecordArrays || !module.PackageUnits.Any(u => u.HasArrayPorts)))
            throw new InvalidDataException(SeparateEqualityOwner);
        if (module.RequiresReadBindings) throw new InvalidDataException(OwnerRequirement);
        // Only the new root can acquire this profile here. Publish a
        // complete immutable module without changing any input pins.
        return module.WithStorage(profile, nested.Contains(name));
    }

    private GiveModule WithStorage(ImportedStorage profile, bool nested)
    {
        if (profile == OwnerProfile && nested == HasPrivateCollections) return this;
        return new GiveModule(scoped!, feature)
        {
            Dependencies = Dependencies, HasExtendedBinding = HasExtendedBinding,
            Reads = Reads, OwnerProfile = profile, HasPrivateCollections = nested
        };
    }

    /// <summary>Link one explicitly imported root and the supplied pinned modules.</summary>
    public GiveBinding LinkWithImports(SyntaxTree consumer, ImmutableArray<GiveModule> modules,
        GiveConstantLimits limits, CancellationToken cancellation = default) =>
        LinkScoped(consumer, [this, .. modules], GiveTextMode.Inline, limits, cancellation, Name);

    internal static void ValidateDependencies(ImmutableArray<GiveModule> modules)
    {
        if (!modules.Any(m => !m.Dependencies.IsEmpty)) return;
        var byName = Index(modules);
        foreach (var module in modules)
            foreach (var edge in module.Dependencies)
                if (!byName.TryGetValue(edge.Name, out var supplied) || edge.Sha256 != supplied.Pin)
                    throw new InvalidDataException($"'{module.Name}' requires pinned module '{edge.Name}' at SHA-256 {edge.Sha256}.");
    }

    private static Dictionary<string, GiveModule> Index(ImmutableArray<GiveModule> modules)
    {
        var index = new Dictionary<string, GiveModule>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (module.scoped == null || !index.TryAdd(module.Name, module))
                throw new InvalidDataException($"Expected distinct scoped modules. Check '{module.Name}'.");
        return index;
    }

    // A dependency may be shared by several direct imports. It is supplied
    // once, and only an explicit edge grants visibility to its declarations.
    private static ImmutableArray<GiveModuleDependency> RequireClosure(
        IEnumerable<string> imported, ImmutableArray<GiveModule> modules)
    {
        var names = imported.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var byName = Index(modules);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(names);
        while (pending.TryPop(out var name))
        {
            if (!reached.Add(name)) continue;
            if (!byName.TryGetValue(name, out var dependency))
                throw new InvalidDataException($"Missing pinned module '{name}'. Supply --module FILE SHA256.");
            foreach (var edge in dependency.Dependencies) pending.Push(edge.Name);
        }
        if (reached.Count != modules.Length)
            throw new InvalidDataException($"Module '{byName.Keys.First(k => !reached.Contains(k))}' is outside the declared import closure.");
        ValidateDependencies(modules);
        return [.. names.Select(n => new GiveModuleDependency(n, byName[n].Pin))];
    }

    private sealed record Input(string Name, byte[] Bytes, string Pin, ImmutableArray<GiveModuleDependency> Dependencies);

    private static Input InspectDocument(ReadOnlyMemory<byte> document, string pin, GiveTextMode mode)
    {
        if (document.Length > MaxBytes) throw new InvalidDataException("Oversize module or incorrect SHA-256 pin.");
        byte[] bytes = document.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Oversize module or incorrect SHA-256 pin.");
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var version) ||
                version.ValueKind != JsonValueKind.String || !root.TryGetProperty("name", out var label) ||
                label.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Expected a Give module document.");
            string name = label.GetString()!;
            string profile = Profile(root, mode);
            if (!HasDependencies(profile))
            {
                if (root.TryGetProperty("dependencies", out _))
                    throw new InvalidDataException("External dependencies require give.module.v22, give.module.v24, give.module.v26, give.module.v28, give.module.v30, give.module.v32, give.module.v34, give.module.v36, give.module.v37, give.module.v38, give.module.v40, give.module.v42, give.module.v44, give.module.v46 or give.module.v48.");
                return new(name, bytes, pin, []);
            }
            if (mode != GiveTextMode.Inline && StorageFor(profile) != ImportedStorage.None)
                throw new InvalidDataException(OwnerRequirement);
            if (mode != GiveTextMode.Inline && profile == ReadDependencySchema)
                throw new InvalidDataException(ReadRequirement);
            if (mode != GiveTextMode.Inline && profile is NestedDependencySchema or EqualityDependencySchema or OrdinalDependencySchema)
                throw new InvalidDataException(NestedRequirement);
            if (mode != GiveTextMode.Inline && profile == InferenceDependencySchema)
                throw new InvalidDataException(InferenceRequirement);
            if (mode != GiveTextMode.Inline && profile == CollectionDependencySchema)
                throw new InvalidDataException(CollectionRequirement);
            if (mode != GiveTextMode.Inline && profile == PeerDependencySchema)
                throw new InvalidDataException(PeerRequirement);
            if (mode != GiveTextMode.Inline)
                throw new InvalidDataException("Pinned dependencies require current Give.");
            if (!root.TryGetProperty("dependencies", out var imports) || imports.ValueKind != JsonValueKind.Array ||
                imports.GetArrayLength() is < 1 or > 62)
                throw new InvalidDataException("Expected a non-empty, bounded list of pinned imports.");
            var edges = ImmutableArray.CreateBuilder<GiveModuleDependency>();
            string? previous = null;
            foreach (var item in imports.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var key) || key.GetString() is not { Length: > 0 } dependency ||
                    string.CompareOrdinal(previous, dependency) >= 0 ||
                    !item.TryGetProperty("sha256", out var hash) || hash.GetString() is not { Length: 64 } digest)
                    throw new InvalidDataException("Expected distinct ordered module names and SHA-256 pins.");
                previous = dependency;
                edges.Add(new(dependency, digest));
            }
            return new(name, bytes, pin, edges.ToImmutable());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid Give module document.", error);
        }
    }

    // Validate every edge before evaluating a constant. A file supplied later
    // can satisfy an earlier dependency. Keep the public result in input order.
    private static ImmutableArray<GiveModule> ReadSet(GiveTextMode mode,
        IEnumerable<(ReadOnlyMemory<byte> Document, string Pin)> modules, ConstantBuild build)
    {
        var inputs = new List<Input>();
        foreach (var (document, pin) in modules)
        {
            build.Cancellation.ThrowIfCancellationRequested();
            if (inputs.Count == 63) throw new InvalidDataException("At most 63 pinned modules.");
            inputs.Add(InspectDocument(document, pin, mode));
        }
        bool dependent = inputs.Any(d => !d.Dependencies.IsEmpty);
        if (!dependent)
            return [.. inputs.Select(d => ReadCore(d.Bytes, d.Pin, build, mode))];

        var byName = new Dictionary<string, Input>(StringComparer.Ordinal);
        foreach (var input in inputs)
            if (!byName.TryAdd(input.Name, input))
                throw new InvalidDataException($"Duplicate module namespace '{input.Name}'.");
        var ready = new Dictionary<string, GiveModule>(StringComparer.Ordinal);
        var order = new List<Input>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        void Visit(Input input)
        {
            if (visited.Contains(input.Name)) return;
            if (!active.Add(input.Name)) throw new InvalidDataException($"Cyclic import '{input.Name}'.");
            foreach (var edge in input.Dependencies)
            {
                if (!byName.TryGetValue(edge.Name, out var target))
                    throw new InvalidDataException($"Missing pinned module '{edge.Name}' for '{input.Name}'.");
                Visit(target);
                if (edge.Sha256 != target.Pin)
                    throw new InvalidDataException($"Stale pin for module '{edge.Name}' imported by '{input.Name}'.");
            }
            active.Remove(input.Name);
            visited.Add(input.Name);
            order.Add(input);
        }
        foreach (var input in inputs) Visit(input);
        foreach (var input in order)
        {
            build.Cancellation.ThrowIfCancellationRequested();
            var closure = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>(input.Dependencies.Select(d => d.Name));
            while (pending.TryPop(out var name))
                if (closure.Add(name))
                    foreach (var next in byName[name].Dependencies) pending.Push(next.Name);
            var imports = closure.Order(StringComparer.Ordinal).Select(n => ready[n]).ToImmutableArray();
            ready.Add(input.Name, ReadCore(input.Bytes, input.Pin, build, mode, imports));
        }
        var result = inputs.Select(d => ready[d.Name]).ToImmutableArray();
        var owners = GivePackage.CheckLibraries(result, build, out var nested);
        foreach (var module in result)
        {
            if (module.OwnerProfile != owners.GetValueOrDefault(module.Name))
                throw new InvalidDataException($"GV2130: Module '{module.Name}' does not match its imported record profile.");
            if (module.HasPrivateCollections != nested.Contains(module.Name))
                throw new InvalidDataException(FeatureMismatch);
        }
        return result;
    }
}
