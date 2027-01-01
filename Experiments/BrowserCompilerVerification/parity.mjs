// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";

// Public status order. Keep the expected labels independent of the loader.
export const outcomes = Object.freeze([null, "Overflow", "DivisionByZero", "Bounds", "Contract", "InvalidValue"]);

// This function is also evaluated in a real browser realm. Pass the
// standalone compiler and source only. Exercise both exports directly,
// including errorOffset on successful input, outside the page worker.
export async function direct({ image, sources }) {
    const raw = Uint8Array.from(atob(image), ch => ch.charCodeAt(0));
    const compiler = await WebAssembly.compile(raw);
    if (WebAssembly.Module.imports(compiler).length) throw new Error("Unexpected compiler imports");
    const { memory, run, errorOffset } = new WebAssembly.Instance(compiler).exports;
    const view = new Uint8Array(memory.buffer);
    const encoder = new TextEncoder();
    return sources.map(source => {
        try {
            const input = encoder.encode(source);
            view.set(input);
            const [status, size] = run(input.length);
            if (status || size < 0 || size > view.length) throw new Error("run returned " + [status, size]);
            const bytes = Array.from(view.subarray(0, size));
            if (size) view.set(input);
            const intact = () => input.every((v, i) => view[i] === v);
            if (!intact()) throw new Error("run overwrote refused input");
            const [fault, offset] = errorOffset(input.length);
            if (fault || !intact()) throw new Error("errorOffset failed or overwrote input");
            return { bytes, offset };
        } catch (error) {
            return { problem: error.message };
        }
    });
}

// Run the two Wasm entries with their value host on the page thread.
// Only the trusted host is loaded as JavaScript. Each test stays text data.
export async function hosted({ host, compiler, diagnostics, sources }) {
    const url = URL.createObjectURL(new Blob([host], { type: "text/javascript" }));
    try {
        const { instantiateBrowserWasm } = await import(url);
        async function bind(image) {
            const raw = Uint8Array.from(atob(image), ch => ch.charCodeAt(0));
            return instantiateBrowserWasm(await WebAssembly.compile(raw));
        }
        const emit = await bind(compiler);
        const locate = await bind(diagnostics);
        return sources.map(source => {
            try {
                const image = emit(source);
                const at = locate(source);
                if (image.status || at.status) throw new Error("Compiler status " + [image.status, at.status]);
                if (!(image.value instanceof Uint8Array)) throw new Error("Expected program bytes");
                return { bytes: Array.from(image.value), offset: at.value };
            } catch (error) {
                return { problem: error.message };
            }
        });
    } finally {
        URL.revokeObjectURL(url);
    }
}

// Playwright text insertion can preserve CRLF in WebKit. Accept only the
// original spelling or HTML newline normalization, never an arbitrary edit.
export function editorOffset({ Source, At }, text) {
    if (text === Source) return At;
    const normalize = s => s.replace(/\r\n?/g, "\n");
    assert.equal(text, normalize(Source), "Editor changed more than line endings");
    return normalize(Source.slice(0, At)).length;
}

export function verifyRefusal(expected, received) {
    const { Source, At, ReferenceAt, KnownAt, Code } = expected;
    assert.equal(received.problem, undefined, received.problem);
    assert.equal(received.arity, undefined, "Unexpected arity response");
    if (received.bytes !== undefined)
        assert.equal(received.bytes.length, 0, "Published " + received.bytes.length +
            " bytes for " + (Code ? Code + " at " + ReferenceAt : "unsupported source"));
    assert.equal(received.result, undefined, "Published a result for refused input");
    assert.ok(Number.isInteger(At) && At >= 0 && At <= Source.length, "Invalid refusal offset");
    assert.ok(At === KnownAt || (Code && At === ReferenceAt), "Unrecognized compiler offset " + At);
    assert.equal(received.offset, At, "Expected " + (Code ?? "unsupported") + " at " + At +
        ", got " + received.offset);
}

export function verifyImage({ Name, Image, Calls }, received, worker) {
    assert.equal(received.problem, undefined, received.problem);
    assert.equal(received.arity, undefined, "Unexpected arity response");
    assert.equal(received.offset, worker ? undefined : -1, "Unexpected diagnostic on success");
    assert.ok(received.bytes?.length, "Missing program image");
    const image = Buffer.from(received.bytes).toString("base64");
    assert.equal(image, Image, "Different program image");
    if (worker) {
        const { Status, Value } = Calls[0];
        assert.deepEqual(received.result, { status: Status, value: Value, error: outcomes[Status] },
            "Worker disagrees on first call");
    }
    return { name: Name, image, inputs: Calls.map(c => c.Args) };
}
