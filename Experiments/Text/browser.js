// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Host for compiler-generated text modules. No DOM, network or Node dependencies.
(() => {
    "use strict";
    const maxUnits = 1_048_576;
    const maxLines = 65_536;
    const maxSteps = 256;
    const hex = Array.from({ length: 256 }, (_, i) => i.toString(16).padStart(2, "0"));

    function checkSize(length, unit) {
        if (length > maxUnits) throw new RangeError(`Value exceeds ${maxUnits} ${unit}.`);
    }

    function checkText(text) {
        if (typeof text !== "string") throw new TypeError("Expected text input.");
        checkSize(text.length, "UTF-16 code units");
        // Unicode mode consumes valid surrogate pairs as a single scalar.
        if (/[\uD800-\uDFFF]/u.test(text)) throw new TypeError("Text contains an unpaired surrogate.");
    }

    function decodeUtf8(bytes) {
        try {
            // Treat an initial BOM as data, even on repeated invocations.
            return new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes);
        } catch {
            throw new TypeError("Invalid UTF-8 byte sequence.");
        }
    }

    function toHex(bytes) {
        checkSize(2 * bytes.length, "UTF-16 code units");
        const pairs = new Array(bytes.length);
        for (let i = 0; i < bytes.length; i++) pairs[i] = hex[bytes[i]];
        return pairs.join("");
    }

    function unhex(text) {
        if (text.length % 2 || /[^0-9A-Fa-f]/.test(text))
            throw new TypeError("Expected an even number of hexadecimal digits.");
        const bytes = new Uint8Array(text.length / 2);
        for (let i = 0; i < bytes.length; i++) bytes[i] = parseInt(text.slice(2 * i, 2 * i + 2), 16);
        return bytes;
    }

    function base64(bytes) {
        checkSize(4 * Math.ceil(bytes.length / 3), "UTF-16 code units");
        // Avoid a single call with up to a million arguments.
        const chunks = [];
        for (let i = 0; i < bytes.length; i += 8192)
            chunks.push(String.fromCharCode(...bytes.subarray(i, i + 8192)));
        return btoa(chunks.join(""));
    }

    function unbase64(text) {
        const message = "Expected canonical padded Base64.";
        let raw;
        try { raw = atob(text); }
        catch { throw new TypeError(message); }
        // atob alone accepts whitespace, missing padding and nonzero unused bits.
        if (btoa(raw) !== text) throw new TypeError(message);
        const bytes = new Uint8Array(raw.length);
        for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
        return bytes;
    }

    function concatBytes(a, b) {
        checkSize(a.length + b.length, "bytes");
        const result = new Uint8Array(a.length + b.length);
        result.set(a);
        result.set(b, a.length);
        return result;
    }

    // The handle-based text module and the typed scheduler share one codec table.
    const ops = Object.create(null);
    function bind(name, operand, result, operation, arity = 1) {
        ops[name] = { operand, result, operation, arity };
    }

    bind("Utf8", "text", "bytes", text => new TextEncoder().encode(text));
    bind("DecodeUtf8", "bytes", "text", decodeUtf8);
    bind("Hex", "bytes", "text", toHex);
    bind("Unhex", "text", "bytes", unhex);
    bind("Base64", "bytes", "text", base64);
    bind("Unbase64", "text", "bytes", unbase64);
    bind("SplitLines", "text", "lines", text => text.split(/\r\n?|\n/, maxLines + 1));
    bind("TrimLines", "lines", "lines", lines => lines.map(line => line.trim()));
    bind("NonEmpty", "lines", "lines", lines => lines.filter(line => line.length !== 0));
    bind("Distinct", "lines", "lines", lines => [...new Set(lines)]);
    bind("Sort", "lines", "lines", lines => lines.slice().sort());
    bind("Reverse", "lines", "lines", lines => lines.slice().reverse());
    bind("JoinLines", "lines", "text", lines => lines.join("\n"));
    bind("Trim", "text", "text", text => text.trim());
    bind("Concat", "text", "text", (a, b) => a + b, 2);
    bind("ConcatBytes", "bytes", "bytes", concatBytes, 2);
    bind("AppendLines", "lines", "lines", (a, b) => a.concat(b), 2);

    function validate(kind, value) {
        if (kind === "text") return checkText(value);
        if (kind === "bytes") {
            if (!(value instanceof Uint8Array)) throw new TypeError("Expected bytes.");
            return checkSize(value.length, "bytes");
        }
        if (!Array.isArray(value)) throw new TypeError("Expected lines.");
        if (value.length > maxLines) throw new RangeError(`Value exceeds ${maxLines} lines.`);
        let units = 0;
        for (const line of value) {
            checkText(line);
            units += line.length;
            checkSize(units, "UTF-16 code units");
        }
    }

    function apply(spec, left, right) {
        const value = spec.arity === 1 ? spec.operation(left) : spec.operation(left, right);
        validate(spec.result, value);
        return value;
    }

    globalThis.applyText = function applyText(name, left, right) {
        const spec = ops[name];
        if (!spec) throw new TypeError("Unknown text operation.");
        validate(spec.operand, left);
        if (spec.arity === 2) validate(spec.operand, right);
        else if (right != null) throw new TypeError("Unexpected second operand.");
        return apply(spec, left, right);
    };

    // Text, data and plan kernels use only i32 operands and one i32 result.
    // Check the engine-validated snapshot before any host callback can run.
    globalThis.bindWasmKernels = function bindWasmKernels(source, expected, bindings = new Map(), requireAll = true) {
        if (!(source instanceof ArrayBuffer) && !ArrayBuffer.isView(source))
            throw new TypeError("Expected Wasm bytes in an ArrayBuffer or view.");
        const bytes = source instanceof ArrayBuffer ? new Uint8Array(source).slice() :
            new Uint8Array(source.buffer, source.byteOffset, source.byteLength).slice();
        const module = new WebAssembly.Module(bytes);
        const imports = WebAssembly.Module.imports(module), bcl = Object.create(null);
        for (const {module: owner, name, kind} of imports) {
            if (owner !== "bcl" || kind !== "function" || !bindings.has(name) || Object.hasOwn(bcl, name))
                throw new TypeError("Unexpected or duplicate Wasm import " + owner + "." + name);
            bcl[name] = bindings.get(name).invoke;
        }
        if (requireAll) for (const name of bindings.keys())
            if (!Object.hasOwn(bcl, name)) throw new TypeError("Missing Wasm import bcl." + name);
        const exports = WebAssembly.Module.exports(module);
        for (const {name, kind} of exports)
            if (kind !== "function" || !expected.has(name)) throw new TypeError("Unexpected Wasm export " + name);
        if (exports.length !== expected.size) {
            const names = new Set(exports.map(e => e.name));
            for (const name of expected.keys())
                if (!names.has(name)) throw new TypeError("Missing Wasm export " + name);
        }

        // Module.imports gives names and kinds but omits parameter and result
        // types. The engine has already checked lengths, indices and ordering.
        let pos = 8;
        function unsigned() {
            let n = 0, scale = 1, b;
            do {
                b = bytes[pos++];
                n += (b & 127) * scale;
                scale *= 128;
            } while (b & 128);
            return n;
        }
        function skipName() { const length = unsigned(); pos += length; }
        const sections = [];
        while (pos < bytes.length) {
            const id = bytes[pos++], size = unsigned();
            if (id === 1 || id === 2) sections.push([id, pos]);
            else if (![0, 3, 7, 10].includes(id))
                throw new TypeError("Unexpected Wasm kernel section " + id + ". No memory, state or start function is allowed.");
            pos += size;
        }
        const types = [];
        for (const [id, offset] of sections) {
            pos = offset;
            if (id === 1) {
                for (let i = unsigned(); i > 0; i--) {
                    if (bytes[pos++] !== 0x60) throw new TypeError("Expected a Wasm function type.");
                    const arity = unsigned();
                    if (arity < 1 || arity > 3) throw new TypeError("Expected a Wasm kernel with 1..3 operands.");
                    for (let j = 0; j < arity; j++)
                        if (bytes[pos++] !== 0x7f) throw new TypeError("Expected i32 Wasm kernel parameters.");
                    if (unsigned() !== 1 || bytes[pos++] !== 0x7f)
                        throw new TypeError("Expected one i32 Wasm kernel result.");
                    types.push(arity);
                }
            } else if (id === 2) {
                const count = unsigned();
                for (let i = 0; i < count; i++) {
                    skipName();
                    skipName();
                    const {name} = imports[i];
                    if (bytes[pos++] !== 0 || types[unsigned()] !== bindings.get(name).arity)
                        throw new TypeError("Wrong Wasm import signature for bcl." + name);
                }
            }
        }
        const instance = new WebAssembly.Instance(module, {bcl});
        for (const [name, arity] of expected)
            if (instance.exports[name].length !== arity)
                throw new TypeError("Wrong Wasm export signature for " + name + ". Expected " + arity + " arguments.");
        return instance.exports;
    };

    globalThis.runText = function runText(wasmBytes, input) {
        checkText(input);
        const bindings = new Map();
        // Slot zero is the input. Keep earlier operands immutable and addressable
        // for the life of this instance, even when two operands share a handle.
        const arena = [{ kind: "text", value: input }];

        function read(handle, kind) {
            if (!Number.isInteger(handle) || handle < 0 || handle >= arena.length)
                throw new TypeError("Invalid text runtime handle.");
            const slot = arena[handle];
            if (slot.kind !== kind) throw new TypeError(`Expected a ${kind} handle.`);
            return slot.value;
        }

        for (const [name, spec] of Object.entries(ops)) {
            bindings.set(name, {arity: spec.arity, invoke(...args) {
                if (arena.length > maxSteps) throw new RangeError(`Plan exceeds ${maxSteps} steps.`);
                const left = read(args[0], spec.operand);
                const value = apply(spec, left, spec.arity === 2 ? read(args[1], spec.operand) : undefined);
                return arena.push({ kind: spec.result, value }) - 1;
            }});
        }

        const {run} = globalThis.bindWasmKernels(wasmBytes, new Map([["run", 1]]), bindings, false);
        return read(run(0), "text");
    };
})();
