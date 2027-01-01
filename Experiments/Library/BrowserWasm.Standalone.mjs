// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The caller supplies a trusted compiler produced by EmitStandalone.
// This adapter only transfers input and output. The compiler has no imports.
export function createStandaloneCompiler(module) {
    const expected = {memory: "memory", run: "function", errorOffset: "function"};
    const exports = WebAssembly.Module.exports(module);
    if (exports.some(e => e.name === "diagnostic")) expected.diagnostic = "function";
    if (WebAssembly.Module.imports(module).length || exports.length !== Object.keys(expected).length ||
        !exports.every(e => Object.hasOwn(expected, e.name) && expected[e.name] === e.kind))
        throw new TypeError("Expected an import-free Give compiler");
    const {memory, run, errorOffset, diagnostic} = new WebAssembly.Instance(module).exports;
    const limit = 1 << 20;
    if (run.length !== 1 || errorOffset.length !== 1 || (diagnostic && diagnostic.length !== 1) ||
        !(memory.buffer instanceof ArrayBuffer) || memory.buffer.byteLength !== limit)
        throw new TypeError("Unexpected Give compiler signature or memory size");
    const encoder = new TextEncoder();

    function invoke(entry, length) {
        const pair = entry(length);
        if (!Array.isArray(pair) || pair.length !== 2 || !pair.every(Number.isInteger))
            throw new TypeError("Expected a status and payload");
        const [status, value] = pair;
        if (status !== 0) {
            const error = new RangeError("Give compiler failed with status " + status);
            error.status = status;
            throw error;
        }
        return value;
    }

    return source => {
        if (typeof source !== "string") throw new TypeError("Expected Give source text");
        // TextEncoder replaces lone surrogates. Refuse them before copying.
        if (/[\ud800-\udfff]/u.test(source)) throw new TypeError("Invalid Unicode in source");
        let view = new Uint8Array(memory.buffer);
        let {read, written} = encoder.encodeInto(source, view);
        if (read !== source.length) {
            const tail = encoder.encode(source.slice(read));
            const length = written + tail.length;
            if (length >= 0x7fffffff) throw new RangeError("Source exceeds the compiler's signed byte length");
            memory.grow(Math.ceil((length - view.length) / 65536));
            // Growing memory detaches the old view but preserves the prefix.
            view = new Uint8Array(memory.buffer);
            view.set(tail, written);
            written = length;
        }
        const size = invoke(run, written);
        if (size < 0 || size > limit) throw new RangeError("Invalid program length");
        // Empty output leaves the source intact. Ask for a UTF-16 offset
        // only on refusal. Always detach output from subsequent calls.
        if (size > 0) return {bytes: view.slice(0, size), offset: -1};
        if (diagnostic) {
            const length = invoke(diagnostic, written);
            if (length < 1 || length > 512) throw new RangeError("Invalid diagnostic length");
            const text = new TextDecoder("utf-8", {fatal: true}).decode(view.subarray(0, length));
            const fields = /^(\d+) (\d+) (GB\d{3}) ([ -~]+)$/.exec(text);
            if (!fields) throw new TypeError("Invalid compiler diagnostic");
            const [, start, width, code, message] = fields;
            const offset = Number(start), end = offset + Number(width);
            if (end > source.length || [offset, end].some(at => source.codePointAt(at - 1) > 0xffff ||
                (source[at - 1] === "\r" && source[at] === "\n")))
                throw new RangeError("Invalid diagnostic span");
            return {bytes: new Uint8Array(), offset, diagnostic: {code, message, end}};
        }
        const offset = invoke(errorOffset, written);
        if (offset < 0 || offset > source.length) throw new RangeError("Invalid source offset");
        return {bytes: new Uint8Array(), offset};
    };
}
