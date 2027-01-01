// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Transport the Give decision between two independent, trusted Wasm images.
// Source offsets are UTF-16 units, just like JavaScript string indices.
function readReport(bytes, length) {
    if (!(bytes instanceof Uint8Array) || (bytes.length !== 32 && bytes.length !== 38) ||
        bytes[0] !== 0x47 || bytes[1] !== 0x56 || bytes[2] !== 1 || bytes[3] > 2)
        throw new TypeError("Invalid Give binding report");
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    const read = at => view.getUint32(at, true);
    const status = ["accepted", "refused", "unsupported"][bytes[3]];
    const start = read(4), width = read(8);
    const symbols = read(12), types = read(16), calls = read(20);
    const unsupported = read(24), diagnostics = read(28);
    const code = String.fromCharCode(...bytes.subarray(32));
    if (start + width > length || unsupported > symbols ||
        (status === "refused" ? !/^(?:GV|MS)[0-9]{4}$/.test(code) || !diagnostics : code !== "") ||
        (status === "accepted" && (diagnostics || unsupported || start || width || !symbols)) ||
        (status === "unsupported" && !unsupported && !diagnostics))
        throw new TypeError("Inconsistent Give binding report");
    return {status, start, width, symbols, types, calls, unsupported, diagnostics, code};
}

// Both functions use the text-in, {bytes, offset}-out standalone adapter.
// The emitter receives exactly the string inspected by the binder.
export function createBoundCompiler(bind, emit) {
    if (typeof bind !== "function" || typeof emit !== "function")
        throw new TypeError("Expected binding and emission entries");
    return source => {
        if (typeof source !== "string") throw new TypeError("Expected Give source text");
        const result = bind(source);
        if (result.offset !== -1) throw new TypeError("Binding report unavailable");
        const binding = readReport(result.bytes, source.length);
        if (binding.status !== "accepted")
            return {bytes: new Uint8Array(), offset: binding.start, stage: "binding", binding};
        const {bytes, offset} = emit(source);
        if (!(bytes instanceof Uint8Array) || !Number.isInteger(offset) ||
            (bytes.length ? offset !== -1 : offset < 0 || offset > source.length))
            throw new TypeError("Invalid Give emitter result");
        return {bytes, offset, stage: "emission", binding};
    };
}
