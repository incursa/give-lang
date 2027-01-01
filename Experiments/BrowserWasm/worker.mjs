// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {checkProgramTransfer, checkSource, CompilerRefusal} from "./contract.mjs";
import {execute, UnsupportedEntry} from "./image.mjs";
import {loadCompiler} from "./bind.mjs";

let ready;
async function initialize() {
    if (!globalThis.crypto?.subtle) throw new Error("Open the Give playground in a secure context to check its compiler files.");
    if (!globalThis.WebAssembly?.Module) throw new Error("Enable WebAssembly to use the Give compiler.");
    // The packer links only the selected compiler and its adapter.
    let bundle;
    try { bundle = await import("./assets.mjs"); }
    catch { throw new Error("Cannot load assets.mjs or its compiler adapter. Serve the complete bundle as JavaScript."); }
    return loadCompiler(bundle);
}

function checkRequest(data) {
    if (!Number.isSafeInteger(data?.id) || data.id <= 0)
        throw new TypeError("Expected a positive Give worker request id.");
    const fields = Object.keys(data).length;
    if (data.kind === "compile") {
        if (fields !== 3 || !Object.hasOwn(data, "source"))
            throw new TypeError("Expected only Give source on a compile request.");
        checkSource(data.source);
    } else if (data.kind === "run") {
        if (fields !== 4 || !Object.hasOwn(data, "bytes") || !Object.hasOwn(data, "input"))
            throw new TypeError("Expected program bytes and one input on a run request.");
        checkProgramTransfer(data.bytes);
    } else throw new TypeError("Unknown Give worker request.");
}

async function compileRequest({id, kind, source}) {
    let compile;
    try {
        compile = await (ready ??= initialize());
        const value = compile(source);
        self.postMessage({id, kind, value}, [value.buffer]);
    } catch (error) {
        // Transfer only verified diagnostic fields. A source refusal or a valid
        // entry for another host leaves the compiler available for reuse.
        if (compile && error instanceof CompilerRefusal) {
            const point = error.locationFor(source);
            const diagnostic = error.diagnosticFor(source);
            if (point) return self.postMessage({id, kind, offset: point.offset, ...(diagnostic ? {diagnostic} : {})});
        }
        if (compile && error instanceof UnsupportedEntry)
            return self.postMessage({id, kind, error: error.message});
        // A trap may leave compiler memory inconsistent. A failed module
        // import may be cached. Neither can be reused on the next edit.
        ready = undefined;
        const prefix = compile ? "" : "Cannot initialize the Give compiler. ";
        const reason = error instanceof Error && error.message ? error.message : "Check the compiler files.";
        self.postMessage({id, kind, restart: true, error: prefix + reason});
    }
}

self.onmessage = async ({data}) => {
    const {id, kind} = data ?? {};
    try {
        checkRequest(data);
        if (kind === "compile") return await compileRequest(data);
        // A retained program can run in a replacement worker without
        // initializing the compiler.
        self.postMessage({id, kind, value: execute(data.bytes, data.input)});
    } catch (error) {
        self.postMessage({id, kind, error: error instanceof Error ? error.message : "The Give worker failed."});
    }
};
