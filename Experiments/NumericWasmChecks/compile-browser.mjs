// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {execFileSync} from "node:child_process";
import {writeFileSync} from "node:fs";
import {fileURLToPath} from "node:url";
import {createStandaloneCompiler} from "../Library/BrowserWasm.Standalone.mjs";

const checks = fileURLToPath(new URL("./bin/Release/net10.0/NumericWasmChecks.dll", import.meta.url));
const [mode, input, output, ...extra] = process.argv.slice(2);
if (!["--source-root", "--package"].includes(mode) || !input || !output || extra.length)
    throw new Error("Use --source-root <checkout> or --package <compiler.json>, followed by a new output file");

const args = mode === "--source-root"
    ? ["--compile-browser", input]
    : ["--emit-standalone", input, "Browser.main", "Playground.ErrorOffset"];
const bytes = execFileSync("dotnet", [checks, ...args], {maxBuffer: 64 << 20});
if (!WebAssembly.validate(bytes))
    throw new Error("Invalid compiler module or missing Wasm GC and exception handling support");
const compile = createStandaloneCompiler(await WebAssembly.compile(bytes));
const result = compile("int main(){return 42;}");
if (result.offset !== -1 || !WebAssembly.validate(result.bytes))
    throw new Error("Compiler did not generate a program");
const program = await WebAssembly.compile(result.bytes);
if (WebAssembly.Module.imports(program).length || (await WebAssembly.instantiate(program)).exports.main() !== 42)
    throw new Error("Compiler generated an unexpected program");
const refusal = compile("int main(){return 1 + ;}");
if (refusal.bytes.length !== 0 || refusal.offset !== 22)
    throw new Error("Compiler did not identify the missing operand");
writeFileSync(output, bytes, {flag: "wx"});
console.log("Wrote", bytes.length, "bytes to", output);
