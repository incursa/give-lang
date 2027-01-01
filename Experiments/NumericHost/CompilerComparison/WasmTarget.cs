// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
using Monad.Computation;
using Monad.Library;

namespace CompilerComparison;

// Link the browser backend in isolation. The reference compiler and the
// saved CIL assembly are never inputs to WebAssembly emission.
internal static class WasmTarget
{
    public static void Main(string[] args)
    {
        var work = args.Single();
        var model = EntryPackage.Read(File.ReadAllBytes(Path.Combine(work, "browser.json")));
        void Save(string name, byte[] image)
        {
            using var file = new FileStream(Path.Combine(work, name), FileMode.CreateNew, FileAccess.Write);
            file.Write(image);
            Console.WriteLine($"{name} contains {image.Length} bytes.");
        }
        Save("compiler.wasm", BrowserWasm.Emit(model, "Browser.main"));
        Save("offset.wasm", BrowserWasm.Emit(model, "Playground.ErrorOffset"));
#if STANDALONE
        Save("standalone.wasm", BrowserWasm.EmitStandalone(model, "Browser.main", "Playground.ErrorOffset"));
#endif
    }
}
