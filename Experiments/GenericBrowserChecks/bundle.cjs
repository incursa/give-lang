// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";

const {readdirSync, readFileSync} = require("node:fs");
const {basename, dirname, join} = require("node:path");

// Only the selected local files are available. Nothing on this origin
// can compile a request or supply a prebuilt answer for an example.
async function serve(page, directory, files) {
    const root = "https://give.test/checks/compiler/";
    const assets = new Map();
    for (const file of files) {
        assets.set(root + file, {
            body: readFileSync(join(directory, file)),
            contentType: file.endsWith(".wasm") ? "application/wasm" : "text/javascript"
        });
    }
    assets.set(root, {body: "<!doctype html><title>Give compiler checks</title>", contentType: "text/html"});
    const unexpected = [];
    await page.route("**/*", route => {
        const request = route.request();
        const asset = assets.get(request.url());
        if (asset && request.method() === "GET") return route.fulfill(asset);
        unexpected.push(request.method() + " " + request.url());
        return route.abort();
    });
    await page.goto(root);
    await page.addScriptTag({path: join(__dirname, "observe.js")});
    return unexpected;
}

async function loadStandalone(page, path) {
    if (basename(path) !== "give-compiler.wasm") throw new Error("Expected give-compiler.wasm");
    const unexpected = await serve(page, dirname(path),
        ["give-compiler.wasm", "BrowserWasm.Standalone.mjs", "playground.mjs"]);
    await page.evaluate(async () => {
        const {createStandaloneCompiler} = await import(new URL("BrowserWasm.Standalone.mjs", location.href));
        const {loadProgram} = await import(new URL("playground.mjs", location.href));
        const module = await WebAssembly.compileStreaming(fetch("give-compiler.wasm"));
        if (WebAssembly.Module.imports(module).length) throw new Error("Unexpected compiler imports");
        const compile = createStandaloneCompiler(module);
        window.compileProbe = (probe, positivePassed) =>
            observeStandalone(probe, compile(probe.source), loadProgram, positivePassed);
    });
    return unexpected;
}

// BrowserIntegration distributes the same editor entry with either one
// import-free image or separate compiler and location images.
function bundleFiles(names) {
    const files = ["entry.mjs", "playground.mjs"];
    const standalone = names.has("give-compiler.wasm");
    if (standalone) files.push("give-compiler.wasm", "BrowserWasm.Standalone.mjs");
    else files.push("backend.mjs", "BrowserWasm.mjs", "compiler.wasm", "offset.wasm");
    if (standalone || names.has("compilerBackend.mjs")) {
        files.push("compilerBackend.mjs", "compilerDiagnostics.mjs");
        if (!standalone) files.push("compiler.mjs");
    }
    for (const file of files)
        if (!names.has(file)) throw new Error("Missing browser artifact " + file);
    return files;
}

async function loadBundle(page, directory) {
    const files = bundleFiles(new Set(readdirSync(directory)));
    const shared = files.includes("compilerDiagnostics.mjs");
    const unexpected = await serve(page, directory, files);
    await page.evaluate(async shared => {
        const {default: backend} = await import(new URL("entry.mjs", location.href));
        const Refusal = shared && (await import(new URL("compilerDiagnostics.mjs", location.href))).CompilerRefusal;
        if (backend.mode !== "self-hosted-compiler-wasm")
            throw new Error("Expected the self-hosted browser compiler");
        let retained;
        window.compileProbe = async (probe, positivePassed) => {
            let execute;
            try {
                // Every edit has the same URL. Only the source text changes.
                execute = await backend.compile({source: probe.source, url: "./edited.wasm"});
            } catch (error) {
                const offset = refusalOffset(error, probe.source, Refusal);
                if (retained) await verifyExecution(retained.probe, retained.execute);
                return observe(probe, {offset}, positivePassed);
            }
            if (probe.reject) throw new Error("The editor accepted an invalid edit");
            await verifyExecution(probe, execute);
            if (retained) await verifyExecution(retained.probe, retained.execute);
            retained = {probe, execute};
            return {state: "executed", samples: probe.samples.length};
        };
    }, shared);
    return unexpected;
}

module.exports = {bundleFiles, loadBundle, loadStandalone};
