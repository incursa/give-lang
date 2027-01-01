// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {checkSource, emitted} from "./contract.mjs";
import {compilerImage, compilerLimit, programModule, standaloneModule} from "./image.mjs";

// Image names and expected bytes are fixed at packaging time.
// Never use the example URL or user source to select compiler resources.
function checkAsset(name, expected) {
    const {length, sha256} = expected ?? {};
    if (!expected || !Object.hasOwn(expected, "length") || !Object.hasOwn(expected, "sha256") ||
        !Number.isInteger(length) || length < 1 || length > compilerLimit ||
        typeof sha256 !== "string" || !/^[0-9a-f]{64}$/.test(sha256))
        throw new Error("Invalid compiler package metadata for " + name + ".");
    return {name, length, sha256};
}

function checkLength(name, actual, expected) {
    if (actual > expected) throw new Error(name + " exceeds its packaged length.");
    if (actual < expected) throw new Error("Incomplete " + name + ". Check the compiler files.");
}

async function download(expected, signal) {
    const {name} = expected;
    let response;
    try {
        response = await fetch(new URL(name, import.meta.url), {
            mode: "same-origin", redirect: "error", credentials: "omit", referrerPolicy: "no-referrer", signal
        });
    } catch { throw new Error("Cannot load " + name + " from the local compiler directory."); }
    if (response.status === 206 || response.headers.has("Content-Range"))
        throw new Error("Partial response for " + name + " (HTTP " + response.status + "). Serve the complete file.");
    if (response.status !== 200 || !response.body)
        throw new Error("Cannot load " + name + " (HTTP " + response.status + "). Serve the complete file with HTTP 200.");
    const type = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase();
    if (type === "text/html" || type === "application/xhtml+xml")
        throw new Error("Received HTML for " + name + ". Check the static compiler path and site redirects.");

    // Fetch exposes decoded bytes. The header may describe a compressed
    // representation and is never a substitute for checking every chunk.
    const encoding = response.headers.get("Content-Encoding")?.toLowerCase();
    const length = response.headers.get("Content-Length");
    if (length !== null && (!encoding || encoding === "identity")) {
        if (!/^[0-9]+$/.test(length) || !Number.isSafeInteger(Number(length)))
            throw new Error("Invalid Content-Length for " + name + ".");
        checkLength(name, Number(length), expected.length);
    }

    const bytes = new Uint8Array(expected.length);
    let used = 0;
    try {
        const reader = response.body.getReader();
        try {
            while (true) {
                const {value, done} = await reader.read();
                if (done) break;
                used += value.byteLength;
                if (used > bytes.length) break;
                bytes.set(value, used - value.byteLength);
            }
        } finally { reader.releaseLock(); }
    } catch { throw new Error("Cannot read " + name + ". Check the connection and the static file encoding."); }
    checkLength(name, used, bytes.length);
    let digest;
    try { digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes)); }
    catch { throw new Error("Cannot verify " + name + ". Check Web Crypto support in this browser."); }
    if (Array.from(digest, b => b.toString(16).padStart(2, "0")).join("") !== expected.sha256)
        throw new Error(name + " digest mismatch. Use files from the same compiler build.");
    return bytes;
}

export async function loadCompiler(bundle) {
    const {assets, profile} = bundle;
    if (profile !== "standalone" && profile !== "values")
        throw new TypeError("Unknown Give compiler profile. Rebuild the browser bundle.");
    const single = profile === "standalone";
    const names = single ? ["give-compiler.wasm"] : ["compiler.wasm", "offset.wasm"];
    const adapters = single ? {createStandaloneCompiler: bundle.createStandaloneCompiler} :
        {createWasmCompiler: bundle.createWasmCompiler, instantiateBrowserWasm: bundle.instantiateBrowserWasm};
    for (const [name, adapter] of Object.entries(adapters))
        if (typeof adapter !== "function") throw new TypeError("Missing compiler adapter " + name + " in assets.mjs.");
    if (!assets || Object.keys(assets).length !== names.length || names.some(name => !Object.hasOwn(assets, name)))
        throw new TypeError("The compiler file list in assets.mjs does not match the " + profile + " profile.");
    // Keep the validated lengths, digests and factories together across
    // both downloads, even if the caller changes the original manifest.
    const files = names.map(name => checkAsset(name, assets[name]));
    const controller = new AbortController();
    try {
        const [emit, offset] = await Promise.all(files.map(file => download(file, controller.signal)));
        if (single) return bindStandalone(adapters.createStandaloneCompiler, emit);
        return bindCompiler(adapters.createWasmCompiler, adapters.instantiateBrowserWasm, emit, offset);
    } catch (error) {
        // Stop unread bodies and any sibling download. Preserve the error
        // that caused the failure even if the other response never ends.
        controller.abort();
        throw error;
    }
}

// Both entries come from one trusted compiler build. The adapter checks
// their give.browser.values metadata and the value host binds the imports.
export function bindCompiler(createWasmCompiler, instantiateBrowserWasm, image, diagnostics) {
    const compiler = compilerImage(image, "compiler.wasm");
    const offset = compilerImage(diagnostics, "offset.wasm");
    return checkedCompiler(createWasmCompiler(instantiateBrowserWasm, compiler, offset));
}

export function bindStandalone(createStandaloneCompiler, image) {
    return checkedCompiler(createStandaloneCompiler(standaloneModule(image)));
}

function checkedCompiler(compile) {
    if (typeof compile !== "function") throw new TypeError("The Give adapter did not return a compiler.");
    return function compileSource(source) {
        checkSource(source);
        let response;
        try { response = compile(source); }
        catch (error) {
            if (error instanceof WebAssembly.RuntimeError)
                throw new Error("The Give browser compiler trapped. Check the compiler build and retry the edit.");
            if (Number.isInteger(error?.status))
                throw new Error("The Give browser compiler failed with status " + error.status + ".");
            throw new Error("The Give browser compiler stopped. " +
                (error instanceof Error ? error.message : "Check the compiler files."));
        }
        const bytes = emitted(source, response);
        programModule(bytes);
        return bytes;
    };
}
