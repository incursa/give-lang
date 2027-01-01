// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Only load the matching runtime and images from a trusted build.
import {readFileSync} from "node:fs";
import {resolve} from "node:path";
import {pathToFileURL} from "node:url";

export async function openBrowserCompiler(args) {
    const [directory, mode] = args;
    if (!directory || directory.startsWith("--") ||
        !(args.length === 1 || (args.length === 2 && mode === "--standalone")))
        throw new Error("Expected <compiler-artifacts> [--standalone]");
    const artifact = name => pathToFileURL(resolve(directory, name));
    const {loadProgram} = await import(artifact("playground.mjs"));
    if (mode === "--standalone") {
        const {createStandaloneCompiler} = await import(artifact("BrowserWasm.Standalone.mjs"));
        const module = await WebAssembly.compile(readFileSync(artifact("give-compiler.wasm")));
        if (WebAssembly.Module.imports(module).length !== 0)
            throw new Error("Expected an import-free compiler");
        return {compile: createStandaloneCompiler(module), loadProgram};
    }
    const {instantiateBrowserWasm} = await import(artifact("BrowserWasm.mjs"));
    const {createWasmCompiler} = await import(artifact("compiler.mjs"));
    const compile = createWasmCompiler(instantiateBrowserWasm,
        readFileSync(artifact("compiler.wasm")), readFileSync(artifact("offset.wasm")));
    return {compile, loadProgram};
}
