// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Package only trusted outputs of the WasmCompiler browser target. No
// compiler source, plans, example modules or .NET assemblies are served.
import {createHash} from "node:crypto";
import {existsSync, mkdirSync, readFileSync, statSync, writeFileSync} from "node:fs";
import {dirname, join, resolve} from "node:path";
import {pathToFileURL} from "node:url";
import {CompilerRefusal} from "./contract.mjs";
import {bindCompiler, bindStandalone} from "./bind.mjs";
import {compilerLimit, execute} from "./image.mjs";
import {compilerNotices} from "./notices.mjs";

async function pack(args) {
    const standalone = args[0] === "--standalone";
    if (standalone) args.shift();
    if (args.length !== 2 || args[0].startsWith("--"))
        throw new Error("Usage: node pack.mjs [--standalone] <compiler artifacts> <new bundle directory>");
    const dir = resolve(args[0]), output = resolve(args[1]);
    if (existsSync(output)) throw new Error("Choose a new bundle directory. The destination already exists.");

    const files = new Map(compilerNotices), assets = {};
    const profile = standalone ? "standalone" : "values";
    const images = standalone ? ["give-compiler.wasm"] : ["compiler.wasm", "offset.wasm"];
    const adapters = standalone ? {"BrowserWasm.Standalone.mjs": "createStandaloneCompiler"} :
        {"compiler.mjs": "createWasmCompiler", "BrowserWasm.mjs": "instantiateBrowserWasm"};
    const file = name => join(dir, name);
    for (const name of [...images, ...Object.keys(adapters)]) {
        const stat = statSync(file(name), {throwIfNoEntry: false});
        if (!stat?.isFile()) throw new Error("Missing " + name + " for the " + profile + " compiler.");
        if (!stat.size || stat.size > compilerLimit) throw new RangeError("Invalid size for " + name + ".");
        files.set(name, readFileSync(file(name)));
    }
    for (const name of images) {
        const bytes = files.get(name);
        assets[name] = {length: bytes.length, sha256: createHash("sha256").update(bytes).digest("hex")};
    }

    const exports = [], bindings = {};
    for (const [name, binding] of Object.entries(adapters)) {
        bindings[binding] = (await import(pathToFileURL(file(name))))[binding];
        if (typeof bindings[binding] !== "function") throw new TypeError("Expected " + binding + " in " + name + ".");
        exports.push('export {' + binding + '} from "./' + name + '";');
    }
    const image = files.get(images[0]);
    const compile = standalone ? bindStandalone(bindings.createStandaloneCompiler, image) :
        bindCompiler(bindings.createWasmCompiler, bindings.instantiateBrowserWasm, image, files.get("offset.wasm"));
    const [status, answer] = execute(compile("int main(int n) { return n + 1; }"), 41n);
    if (status !== 0 || answer !== 42) throw new Error("The compiler did not pass its one-input check.");
    const bad = "int main(int n) { return n + ; }";
    try {
        compile(bad);
        throw new Error("The compiler accepted a missing operand.");
    } catch (error) {
        if (!(error instanceof CompilerRefusal) || error.locationFor(bad)?.offset !== bad.indexOf(";"))
            throw error;
    }

    files.set("assets.mjs", [
        'export const profile = "' + profile + '";', ...exports,
        "export const assets = " + JSON.stringify(assets, null, 2) + ";", ""
    ].join("\n"));
    // Write the public entry point last, after every dependency.
    for (const name of ["worker.mjs", "contract.mjs", "image.mjs", "bind.mjs", "backend.d.mts", "backend.mjs"])
        files.set(name, readFileSync(new URL(name, import.meta.url)));
    mkdirSync(dirname(output), {recursive: true});
    mkdirSync(output);
    for (const [name, content] of files) writeFileSync(join(output, name), content, {flag: "wx"});
    console.log("Give compiler backend", join(output, "backend.mjs"));
}

try { await pack(process.argv.slice(2)); }
catch (error) {
    console.error("Cannot package the Give browser compiler. " + error.message);
    process.exitCode = 1;
}
