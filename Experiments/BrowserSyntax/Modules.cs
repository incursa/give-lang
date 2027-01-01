// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#if BROWSER_WASM
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

// Build the generator and its consumer independently. The browser
// compiler that consumes the printed text comes from a separate bundle.
internal static class Modules
{
    internal static void Emit(string output, string[] files, string[] names)
    {
        var utf8 = new UTF8Encoding(false, true);
        var sources = files.Select(file => new SourceText(File.ReadAllText(file, utf8), file));
        var package = new GivePackage([.. sources], entries: [.. names]).Model;
        var model = EntryPackage.Read(package.Write());
        foreach (var name in names)
        {
            var image = BrowserWasm.Emit(model, name);
            Program.Save(Path.Combine(output, name + ".wasm"), image);
            Console.WriteLine($"{name} ({image.Length} bytes)");
        }
    }
}
#endif
