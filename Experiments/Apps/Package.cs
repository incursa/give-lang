// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Security.Cryptography;
using Monad.Compiler;

namespace Monad.Apps;

internal sealed record Package(int Version, Flow Graph, Manifest Manifest, string CilHash, string WasmHash,
    Dictionary<string, Site>? Sites = null)
{
    internal static (Package App, byte[] Cil, byte[] Wasm, string Source) Compile(string path)
    {
        if (!GiveProject.IsSourcePath(path))
            throw new InvalidDataException("Expected a .gv program and its adjacent .app.json manifest.");
        string source = File.ReadAllText(path);
        var tree = SyntaxTree.ParseText(source, path);
        var emit = new Compilation(tree).Emit();
        if (!emit.Success)
            throw new InvalidDataException(string.Join("\n", emit.Diagnostics.Select(tree.SourceText.Format)));
        var graph = emit.Graph!;
        Verifier.Verify(graph);
        var manifest = Manifest.Parse(File.ReadAllText(Path.ChangeExtension(path, ".app.json")));
        manifest.Validate(graph);
        byte[] cil = Cil.Emit(graph), wasm = Wasm.Emit(graph);
        return (new(1, graph, manifest, Hash(cil), Hash(wasm), Site.Create(emit, tree.SourceText)), cil, wasm, source);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static Func<int,int,int,int> Load(byte[] cil) =>
        Assembly.Load(cil).GetType("Monad.Generated.App", true)!.GetMethod("Eval")!
            .CreateDelegate<Func<int,int,int,int>>();

    internal static (Package App, byte[] Cil) Read(string dir)
    {
        var app = Format.Parse<Package>(File.ReadAllText(Path.Combine(dir, "app.json")));
        if (app.Version != 1) throw new InvalidDataException("Unknown app format.");
        Verifier.Verify(app.Graph);
        app.Manifest.Validate(app.Graph);
        byte[] bytes = File.ReadAllBytes(Path.Combine(dir, "app.dll"));
        if (Hash(bytes) != app.CilHash) throw new InvalidDataException("Mismatched app.dll. Rebuild the application.");
        return (app, bytes);
    }

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(Package).Assembly.GetManifestResourceStream("Apps." + name)!);
        return reader.ReadToEnd();
    }

    internal static void Browser(IEnumerable<(Package App, byte[] Wasm, string Source)> apps, string file)
    {
        // Default JSON escaping keeps source and manifest text inert inside a script.
        string data = Format.Json(apps.Select(a => new { a.App.Graph, a.App.Manifest, a.App.Sites, a.App.WasmHash, a.Wasm, a.Source }).ToArray());
        var html = Resource("index.html").Replace("/*HOST*/", Resource("browser.js"))
            .Replace("/*MAP*/", Resource("map.js")).Replace("/*APPS*/", data);
        File.WriteAllText(file, html);
    }

    internal static void Build(string source, string dir)
    {
        var (app, cil, wasm, text) = Compile(source);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "app.dll"), cil);
        File.WriteAllBytes(Path.Combine(dir, "app.wasm"), wasm);
        File.WriteAllText(Path.Combine(dir, "app.json"), Format.Json(app));
        Browser([(app, wasm, text)], Path.Combine(dir, "index.html"));

        // Ship the framework-dependent console host next to the generated code.
        foreach (var name in new[] { "Apps.dll", "Apps.deps.json", "Apps.runtimeconfig.json", "Monad.Simulation.dll", "Monad.Compiler.dll", "Monad.Computation.dll" })
        {
            string from = Path.Combine(AppContext.BaseDirectory, name);
            string to = Path.GetFullPath(Path.Combine(dir, name));
            if (from != to) File.Copy(from, to, true);
        }
    }
}
