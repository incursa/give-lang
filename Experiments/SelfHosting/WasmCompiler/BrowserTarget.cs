// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;

// The same reopened package feeds the checked runner and both Wasm entries.
// This driver links the unmodified browser backend separately so a checkout
// can exercise it before the target sources land in the Library project.
static class BrowserTarget
{
    static void Main(string[] args)
    {
        string directory = args.Single();
        var model = EntryPackage.Read(File.ReadAllBytes(Path.Combine(directory, "browser.json")));
        void Emit(string entry, string type, string file)
        {
            var signature = model.Analyze(entry);
            if (signature.Inputs is not ["text"] || signature.Output != type)
                throw new InvalidDataException($"Unexpected {entry} signature.");
            byte[] image = BrowserWasm.Emit(model, entry);
            File.WriteAllBytes(Path.Combine(directory, file), image);
            Console.WriteLine($"BrowserWasm emitted {entry} (text -> {type}, {image.Length} bytes).");
        }
        Emit("Browser.main", "bytes", "compiler.wasm");
        Emit("Playground.ErrorOffset", "int", "offset.wasm");
#if STANDALONE
        // The worker can cancel the compiler. Counting every frame ever
        // allocated penalizes long edits even when old frames are collectible.
        const string diagnostic = "Playground.DiagnosticBytes";
        byte[] compiler = BrowserWasm.EmitStandalone(model, "Browser.main", "Playground.ErrorOffset",
            model.Exports.Contains(diagnostic) ? diagnostic : null, limitFrames: false);
        File.WriteAllBytes(Path.Combine(directory, "give-compiler.wasm"), compiler);
        Console.WriteLine($"Standalone browser compiler and diagnostics ({compiler.Length} bytes).");
#endif
    }
}
