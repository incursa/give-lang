// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Inlined in the two offline pages and the isolated calculation worker.
// This host accepts the Give integer entry point, never a general Wasm program.
globalThis.GiveNumeric = (() => {
    "use strict";
    const moduleLimit = 8 * 1024 * 1024, manifestLimit = 32 * 1024, page = 65536;
    const hash = s => typeof s === "string" && /^[a-f0-9]{64}$/.test(s);
    const inRange = n => typeof n === "bigint" && n >= -2147483648n && n <= 2147483647n;

    function integer(text) {
        if (typeof text === "string" && text.length <= 32 && /^[+-]?[0-9]+$/.test(text.trim())) {
            const n = BigInt(text.trim());
            if (inRange(n)) return n;
        }
        throw new RangeError("Enter an integer between −2147483648 and 2147483647.");
    }

    function manifest(raw) {
        let source, api;
        try {
            source = new TextDecoder("utf-8", {fatal: true}).decode(raw);
            api = JSON.parse(source);
        } catch {
            throw new TypeError("api.json must be valid UTF-8 JSON.");
        }
        if (!api || typeof api !== "object" || Array.isArray(api))
            throw new TypeError("Expected an object in api.json.");

        // Both supported manifests are flat apart from the leaves array.
        // JSON.parse keeps the last spelling of a repeated property.
        const keys = new Set();
        for (const [token] of source.matchAll(/"(?:[^"\\]|\\.)*"\s*:?/g)) {
            if (!token.endsWith(":")) continue;
            const key = JSON.parse(token.slice(0, -1));
            if (keys.has(key)) throw new TypeError("Duplicate property in api.json.");
            keys.add(key);
        }
        let digest;
        if (api.schema === "give.compilation.v1") {
            if (api.target !== "wasm" || api.cilSha256 !== null)
                throw new TypeError("Choose output from give compile --target wasm.");
            if (api.program !== "numeric" || api.file !== "GiveNumeric.wasm")
                throw new TypeError("Expected a numeric build for GiveNumeric.wasm. Console entries need a Console host.");
            if ("wasmSha256" in api || "wasmExport" in api)
                throw new TypeError("Conflicting target metadata in api.json. Choose one build.");
            digest = api.imageSha256;
        } else if (api.schema === "give.numeric.v1" || api.schema === "give.numeric.v2") {
            if (api.wasmExport !== "run" || api.assembly !== "GiveNumeric" ||
                api.type !== "Give.Generated.Numeric" || api.method !== "Run" || !hash(api.assemblySha256))
                throw new TypeError("Expected the Give numeric pair manifest with Wasm export run.");
            if (!Array.isArray(api.leaves) || api.leaves.length !== 1 || api.leaves[0] !== "int")
                throw new TypeError("This page requires exactly one int input. Choose a pure int main(int) program.");
            if ("target" in api || "file" in api || "imageSha256" in api)
                throw new TypeError("Conflicting target metadata in api.json. Choose one build.");
            digest = api.wasmSha256;
        } else {
            throw new TypeError("Unsupported api.json schema. Choose a Give numeric Wasm build or a CIL and Wasm pair.");
        }
        if (api.input !== "int" || api.output !== "int")
            throw new TypeError("This page supports only a pure int main(int) program.");
        if (!hash(api.planSha256) || !hash(digest))
            throw new TypeError("Expected the plan and Wasm SHA-256 digests in api.json.");
        return {plan: api.planSha256, digest};
    }

    async function read(file, limit, units) {
        if (!Number.isSafeInteger(file.size) || file.size <= 0 || file.size > limit)
            throw new RangeError(file.name + " must be nonempty and at most " + units + ".");
        try {
            const data = await file.arrayBuffer();
            if (data instanceof ArrayBuffer && data.byteLength === file.size) return new Uint8Array(data);
        } catch { /* Report a file error without exposing a local path. */ }
        throw new Error("Could not read " + file.name + ". Select both files again.");
    }

    async function files(pair) {
        const meta = Array.isArray(pair) && pair.find(f => f?.name === "api.json");
        const image = Array.isArray(pair) && pair.find(f => f?.name === "GiveNumeric.wasm");
        if (!meta || !image || pair.length !== 2)
            throw new TypeError("Select api.json and GiveNumeric.wasm together from the same build.");
        const entry = manifest(await read(meta, manifestLimit, "32 KiB"));
        return {...entry, bytes: await read(image, moduleLimit, "8 MiB")};
    }

    // The engine checks section bounds, indices and encoding. Inspect that
    // same snapshot for information the browser's export descriptors omit.
    function layout(module, bytes) {
        if (WebAssembly.Module.imports(module).length)
            throw new TypeError("GiveNumeric.wasm must have no imports.");
        const exports = WebAssembly.Module.exports(module);
        if (exports.length !== 1 || exports[0].name !== "run" || exports[0].kind !== "function")
            throw new TypeError("Expected run as the only Wasm export. Memory must stay private.");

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
        const sections = new Map();
        while (pos < bytes.length) {
            const id = bytes[pos++], size = unsigned();
            if (id === 8) throw new TypeError("A Give numeric module cannot have a start function.");
            if (id !== 0) {
                if (![1, 3, 5, 7, 10, 11].includes(id))
                    throw new TypeError("Unexpected Wasm section " + id + ". Choose a pure Give numeric module.");
                sections.set(id, pos);
            }
            pos += size;
        }
        pos = sections.get(1);
        if (unsigned() !== 1 || bytes[pos++] !== 0x60 || unsigned() !== 1 || bytes[pos++] !== 0x7e ||
            unsigned() !== 2 || bytes[pos++] !== 0x7f || bytes[pos++] !== 0x7e)
            throw new TypeError("Expected Wasm signature run(i64) -> (i32, i64) for int main(int).");
        pos = sections.get(3);
        if (unsigned() !== 1 || unsigned() !== 0)
            throw new TypeError("Expected one defined Wasm function for the numeric entry point.");

        if (!sections.has(5) && !sections.has(11)) return;
        if (!sections.has(5) || !sections.has(11))
            throw new TypeError("Private Wasm memory requires one initialized table segment.");
        pos = sections.get(5);
        if (unsigned() !== 1 || unsigned() !== 1)
            throw new TypeError("Expected one fixed, unshared 32-bit Wasm memory.");
        const pages = unsigned();
        if (!pages || pages > moduleLimit / page || unsigned() !== pages)
            throw new RangeError("Expected fixed Wasm memory between 1 and 128 pages.");
        pos = sections.get(11);
        if (unsigned() !== 1 || unsigned() !== 0 || bytes[pos++] !== 0x41 ||
            bytes[pos++] !== 0 || bytes[pos++] !== 0x0b)
            throw new TypeError("Expected one active Wasm table segment at offset zero.");
        if (Math.ceil(unsigned() / page) !== pages)
            throw new RangeError("The Wasm table length does not match the declared memory.");
    }

    function result(pair) {
        if (!Array.isArray(pair) || pair.length !== 2 || !Number.isInteger(pair[0]) ||
            pair[0] < 0 || pair[0] > 5 || !inRange(pair[1]) || (pair[0] !== 0 && pair[1] !== 0n))
            throw new TypeError("Invalid Wasm result. Expected status 0 through 5 and an int, zero on failure.");
        return pair;
    }

    async function bind(image, digest) {
        if (!(image instanceof Uint8Array) || !image.length || image.length > moduleLimit)
            throw new RangeError("Expected a nonempty Wasm image of at most 8 MiB.");
        if (!hash(digest)) throw new TypeError("Expected a Wasm SHA-256 digest.");
        if (!globalThis.crypto?.subtle) throw new Error("This browser cannot check the local Wasm digest.");
        if (!globalThis.WebAssembly?.compile) throw new Error("Enable WebAssembly to run this program.");
        const bytes = new Uint8Array(image);
        const actual = await crypto.subtle.digest("SHA-256", bytes);
        if (Array.from(new Uint8Array(actual), n => n.toString(16).padStart(2, "0")).join("") !== digest)
            throw new Error("The Wasm digest differs from the expected value. Choose files from the same build.");
        if (bytes.length < 8 || bytes[0] !== 0 || bytes[1] !== 97 || bytes[2] !== 115 || bytes[3] !== 109)
            throw new TypeError("Missing WebAssembly header. Choose the GiveNumeric.wasm binary from the build.");
        if (bytes[4] !== 1 || bytes[5] || bytes[6] || bytes[7])
            throw new TypeError("Unsupported WebAssembly version. Expected version 1.");
        let module;
        try { module = await WebAssembly.compile(bytes); }
        catch { throw new Error("Cannot compile GiveNumeric.wasm. Check the module and browser WebAssembly support."); }
        layout(module, bytes);
        return function run(n) {
            if (arguments.length !== 1 || !inRange(n)) throw new RangeError("Expected one signed 32-bit integer.");
            let instance;
            try { instance = new WebAssembly.Instance(module); }
            catch { throw new Error("Cannot initialize the numeric module. Check its memory requirements."); }
            let answer;
            try { answer = instance.exports.run(n); }
            catch { throw new Error("The Wasm program trapped before returning a Give status."); }
            return result(answer);
        };
    }

    return Object.freeze({integer, files, bind, result});
})();
