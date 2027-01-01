// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {argument, checkedPair, imageLimit} from "./contract.mjs";

export const compilerLimit = 8 * 1024 * 1024;

// Only the value-host compiler imports primitives. Both the standalone
// compiler and the emitted program are import-free.
const primitives = new Map();
for (const [signature, names] of Object.entries({
    ":r": "frame",
    "i:": "fail",
    "i:r": "box text product bytes",
    "r:i": "target defer fields integer",
    "rf:r": "resolve",
    "ri:r": "read",
    "rii:r": "capture",
    "rir:": "write",
    "r:r": "owner Length CodePointCount character FormatInt CodePoint Byte Utf8 Unhex ByteCount DecodeUtf8 ParseInt Trim Hex",
    "rr:r": "remember CountReplace CountAppend CodePointAt Concat next textEqual ConcatBytes ByteAt",
    "rrr:r": "CodePointRange Slice ReplaceByte"
})) {
    for (const name of names.split(" ")) primitives.set(name, signature);
}
for (const port of ["int", "bool", "char", "bytes", "text"]) {
    primitives.set("ColumnCount." + port, "r:r");
    primitives.set("ColumnGet." + port, "rr:r");
    primitives.set("ColumnAppend." + port, "rr:r");
    primitives.set("ColumnSet." + port, "rrr:r");
}

const program = {
    sections: [0, 1, 3, 5, 6, 7, 10, 11], types: {127: "i", 126: "l"},
    exports: {run: "i:ii", main: "i:i"}
};
const valueHost = {
    sections: [0, 1, 2, 3, 4, 7, 9, 10], types: {127: "i", 111: "r", 112: "f"},
    exports: {run: "r:r"}, producer: "r:r"
};
const standalone = {
    sections: [0, 1, 3, 4, 5, 6, 7, 9, 10, 11, 12, 13], types: {127: "i", 110: "a"},
    exports: {memory: "memory", run: "i:ii", errorOffset: "i:ii"}, producer: "a:a"
};

// A valid program with a different entry arity cannot be called from
// this playground. It does not indicate a broken compiler.
export class UnsupportedEntry extends TypeError {
    constructor(arity) {
        super("Use int main(int). This main takes " + arity + " inputs. The playground supplies one int.");
        this.name = "UnsupportedEntry";
        this.arity = arity;
    }
}

const typeNames = {i: "i32", l: "i64", r: "externref", f: "funcref", a: "anyref"};
function signature(name, encoded) {
    const [inputs, outputs] = encoded.split(":");
    function list(types, noun) {
        if (types.length > 4) return "(" + types.length + " " + noun + ")";
        return "(" + Array.from(types, t => typeNames[t]).join(", ") + ")";
    }
    return name + list(inputs, "inputs") + " -> " +
        (outputs.length === 1 ? typeNames[outputs] : list(outputs, "results"));
}

function checkEntries({run, main}) {
    if (run === program.exports.run && main === program.exports.main) return;
    const [inputs, outputs] = run.split(":");
    if (/^i*$/.test(inputs) && outputs === "ii" && main === inputs + ":i")
        throw new UnsupportedEntry(inputs.length);
    throw new TypeError("Invalid Wasm entries for int main(int). Expected run(i32) -> (i32, i32) and main(i32) -> i32. " +
        "Received " + signature("run", run) + " and " + signature("main", main) + ".");
}

const sectionNames = ["custom", "type", "import", "function", "table", "memory", "global",
    "export", "start", "element", "code", "data", "data count", "tag"];
function sectionName(id) {
    return "Wasm section " + id + (sectionNames[id] ? " (" + sectionNames[id] + ")" : "");
}

// Use this reader only after engine validation of the same private bytes.
// Module.imports and Module.exports omit signatures and storage limits.
class Layout {
    constructor(bytes, label, profile) {
        this.bytes = bytes;
        this.label = label;
        this.pos = 8;
        this.sections = new Map();
        while (this.pos < bytes.length) {
            const id = this.byte(), length = this.unsigned();
            if (id === 8) throw new TypeError(label + " cannot have a start function.");
            if (id === 2 && profile !== valueHost) throw new TypeError(label + " must be import-free.");
            if (!profile.sections.includes(id))
                throw new TypeError(label + " contains unsupported " + sectionName(id) + ".");
            this.sections.set(id, this.pos);
            this.pos += length;
        }
    }

    byte() { return this.bytes[this.pos++]; }

    unsigned() {
        let value = 0, scale = 1, byte;
        do {
            byte = this.byte();
            value += (byte & 127) * scale;
            scale *= 128;
        } while (byte & 128);
        return value;
    }

    section(id) {
        if (!this.sections.has(id)) throw new TypeError(this.label + " is missing " + sectionName(id) + ".");
        this.pos = this.sections.get(id);
        return this.unsigned();
    }

    skipString() {
        const length = this.unsigned();
        this.pos += length;
    }

    vector(codes, sequence) {
        let s = "";
        for (let n = this.unsigned(); n > 0; n--) {
            const code = this.byte();
            // Only (ref null 0) can name the program's private sequence type.
            const t = sequence && code === 0x63 && this.byte() === 0 ? "s" : codes[code];
            if (!t) throw new TypeError(this.label + " has an unsupported Wasm value type 0x" + code.toString(16) + ".");
            s += t;
        }
        return s;
    }

    signatures(profile) {
        const types = [];
        for (let n = this.section(1); n > 0; n--) {
            const shape = this.byte();
            if (shape === 0x60) {
                const sequence = profile === program && types[0] === null;
                types.push(this.vector(profile.types, sequence) + ":" + this.vector(profile.types, sequence));
            } else if (profile === program && !types.length && shape === 0x5e) {
                // The emitter uses one mutable i64 array. It only writes to
                // fresh copies. The type cannot cross either i32 export.
                if (this.byte() !== 0x7e || this.byte() !== 1)
                    throw new TypeError("Expected a private array of mutable i64 cells.");
                types.push(null);
            } else if (profile === standalone && (shape === 0x5e || shape === 0x5f)) {
                // The standalone fixed-width integer backend also boxes a
                // wide word in a private struct with a single immutable i64.
                const fields = shape === 0x5e ? 1 : this.unsigned();
                for (let j = 0; j < fields; j++) {
                    const type = this.byte(), mutable = this.byte();
                    if (type === 0x7e && shape === 0x5f && fields === 1 && mutable === 0) continue;
                    if (![0x6e, 0x7f, 0x78].includes(type))
                        throw new TypeError("Unsupported standalone compiler field type 0x" + type.toString(16) + ".");
                }
                types.push(null);
            } else throw new TypeError(this.label + " contains an unsupported Wasm type definition.");
        }
        return types;
    }

    imports(items, types) {
        if (!this.section(2)) throw new TypeError(this.label + " is missing Give value imports.");
        const seen = new Set();
        for (const item of items) {
            if (item.module !== "give" || item.kind !== "function" || !primitives.has(item.name) || seen.has(item.name))
                throw new TypeError(this.label + " has an unexpected or repeated import " + item.name + ".");
            seen.add(item.name);
            this.skipString();
            this.skipString();
            this.byte(); // function kind
            if (types[this.unsigned()] !== primitives.get(item.name))
                throw new TypeError(this.label + " has the wrong signature for give." + item.name + ".");
        }
    }

    table(profile, imported, functions, types, exports) {
        const defined = functions.length;
        // Only producer functions belong in the compiler's private table.
        // The standalone emitter places primitives before them and two
        // public wrappers after them.
        if (this.section(4) !== 1 || this.byte() !== 0x70 || this.unsigned() !== 1)
            throw new TypeError(this.label + " requires one private funcref table with a maximum.");
        const length = this.unsigned(), maximum = this.unsigned();
        const canReuse = profile === standalone;
        const end = imported + defined - (canReuse ? exports.length - 1 : 0);
        if (!length || maximum !== length || end <= imported || (!canReuse && length !== defined))
            throw new TypeError(this.label + " requires a fixed private function table.");
        if (this.section(9) !== 1 || this.unsigned() !== 0 || this.byte() !== 0x41 ||
            this.byte() !== 0 || this.byte() !== 11 || this.unsigned() !== length)
            throw new TypeError(this.label + " requires a complete active element segment at zero.");
        // Standalone bodies are interned in order of first use. A later
        // slot may only reuse a body we already checked. The first slot
        // starts the contiguous producer range after private primitives.
        let first = imported, next = imported;
        for (let i = 0; i < length; i++) {
            const index = this.unsigned();
            if (canReuse && i === 0) first = next = index;
            if (canReuse && index >= first && index < next) continue;
            if (index !== next || index >= end)
                throw new TypeError(this.label + " has an unexpected function at table index " + i + ".");
            const actual = types[functions[index - imported]];
            if (actual !== profile.producer)
                throw new TypeError(this.label + " table index " + i + " requires " +
                    signature("producer", profile.producer) + ". Received " + signature("producer", actual) + ".");
            next++;
        }
        if (next !== end)
            throw new TypeError(this.label + " has a missing producer at function index " + next + ".");
    }

    // Wasm.gv interns [UTF-16 length, scalar count, scalar ...] records.
    // The engine checks the binary, but an active segment can still extend
    // past memory and trap at instantiation. Check the entire pool first.
    literals() {
        // A private allocation pointer distinguishes the growable program
        // arena from the older, fixed literal-only memory.
        const arena = this.sections.has(6);
        let heap;
        if (arena) {
            if (!this.sections.has(5) || this.section(6) !== 1 || this.byte() !== 0x7f ||
                this.byte() !== 1 || this.byte() !== 0x41)
                throw new TypeError("Program section 6 requires a single mutable i32 global and private memory.");
            heap = this.unsigned();
            if ((this.bytes[this.pos - 1] & 64) || this.byte() !== 11 || heap < 16 || heap % 16)
                throw new TypeError("Invalid arena base.");
        }
        if (!this.sections.has(5) && !this.sections.has(11)) return;
        if ((!arena && !this.sections.has(11)) || this.section(5) !== 1 || this.unsigned() !== (arena ? 0 : 1))
            throw new TypeError("Program memory section 5 requires one fixed, unshared literal pool.");
        const pages = this.unsigned(), maximum = arena ? pages : this.unsigned();
        if (arena && !this.sections.has(11)) {
            if (heap !== 16 || pages !== 1) throw new TypeError("Invalid empty arena.");
            return;
        }
        if (this.section(11) !== 1 || this.unsigned() !== 0 ||
            this.byte() !== 0x41 || this.byte() !== 0 || this.byte() !== 11)
            throw new TypeError("Expected one active literal segment at zero.");
        const length = this.unsigned();
        if (arena && heap !== Math.ceil(length / 16) * 16) throw new TypeError("Arena overlaps or skips the literal pool.");
        if (!length || length % 4 || pages !== maximum || pages !== Math.ceil(length / 65536))
            throw new TypeError("Expected a nonempty, word-aligned literal pool with the minimum fixed page count.");
        const data = new DataView(this.bytes.buffer, this.bytes.byteOffset + this.pos, length);
        let pos = 0;
        while (pos < length) {
            if (length - pos < 8) throw new TypeError("Truncated Give text literal header.");
            const units = data.getUint32(pos, true), count = data.getUint32(pos + 4, true);
            pos += 8;
            if (count > (length - pos) / 4) throw new TypeError("Truncated Give text literal scalars.");
            let actual = count;
            for (let i = 0; i < count; i++, pos += 4) {
                const scalar = data.getUint32(pos, true);
                if (scalar > 0x10ffff || (scalar >= 0xd800 && scalar <= 0xdfff))
                    throw new TypeError("Invalid Unicode scalar in a Give text literal.");
                if (scalar >= 0x10000) actual++;
            }
            if (actual !== units) throw new TypeError("Incorrect UTF-16 length in a Give text literal.");
        }
    }

    memory() {
        // The private source window starts with room for a program image.
        if (this.section(5) !== 1 || this.unsigned() !== 0 || this.unsigned() !== 16)
            throw new TypeError("Expected one growable, unshared compiler memory starting at 16 pages.");
        if (this.sections.has(11) || this.sections.has(12)) {
            const count = this.section(12);
            if (this.section(11) !== count) throw new TypeError("Inconsistent compiler data segments.");
            for (let i = 0; i < count; i++) {
                if (this.unsigned() !== 1)
                    throw new TypeError("Standalone compiler constants must be passive data segments.");
                this.skipString();
            }
        }
    }

    exports(items, profile, types, functions, imported) {
        const detailed = profile === standalone && items.some(e => e.name === "diagnostic");
        const expected = detailed ? {...profile.exports, diagnostic: "i:ii"} : profile.exports;
        if (items.length !== Object.keys(expected).length || items.some(e =>
            !Object.hasOwn(expected, e.name) || e.kind !== (expected[e.name] === "memory" ? "memory" : "function")))
            throw new TypeError(this.label + " must export only " + Object.keys(expected).join(", ") + ".");
        this.section(7);
        const entries = {};
        for (const {name, kind} of items) {
            this.skipString();
            this.byte(); // kind checked above
            const index = this.unsigned() - imported;
            if (kind === "memory") continue;
            if (profile === standalone && index !== functions.length - items.length + Object.keys(expected).indexOf(name))
                throw new TypeError("Unexpected standalone compiler entry index for " + name + ".");
            const actual = types[functions[index]];
            if (profile === program) {
                entries[name] = actual;
                continue;
            }
            if (actual === expected[name]) continue;
            if (profile === standalone)
                throw new TypeError("Expected standalone " + signature(name, expected[name]) +
                    ". Received " + signature(name, actual) + ".");
            throw new TypeError(this.label + " requires a defined run(externref) -> externref entry.");
        }
        if (profile === program) checkEntries(entries);
    }
}

function inspect(bytes, label, profile) {
    if (!globalThis.WebAssembly?.Module) throw new Error("Enable WebAssembly to use the Give compiler.");
    let module;
    try { module = new WebAssembly.Module(bytes); }
    catch {
        const hint = profile === standalone ? " Check Wasm GC and exception handling support." : "";
        throw new TypeError("Cannot compile " + label + ". Expected a valid WebAssembly module." + hint);
    }
    const layout = new Layout(bytes, label, profile);
    const types = layout.signatures(profile);
    const imports = WebAssembly.Module.imports(module);
    if (profile === valueHost) layout.imports(imports, types);
    const functions = new Uint32Array(layout.section(3));
    for (let i = 0; i < functions.length; i++) functions[i] = layout.unsigned();
    const exports = WebAssembly.Module.exports(module);
    if (profile !== program) layout.table(profile, imports.length, functions, types, exports);
    if (profile === standalone) layout.memory();
    if (profile === program) layout.literals();
    layout.exports(exports, profile, types, functions, imports.length);
    return module;
}

function snapshot(image, label) {
    if (!(image instanceof Uint8Array) || !image.length || image.length > compilerLimit)
        throw new RangeError(label + " requires a nonempty compiler image of at most 8 MiB.");
    return new Uint8Array(image);
}

export function compilerImage(image, label) {
    const bytes = snapshot(image, label);
    inspect(bytes, label, valueHost);
    return bytes;
}

export function standaloneModule(image) {
    return inspect(snapshot(image, "give-compiler.wasm"), "give-compiler.wasm", standalone);
}

export function programModule(image) {
    if (!(image instanceof Uint8Array) || !image.length || image.length > imageLimit)
        throw new RangeError("Expected a nonempty Wasm image of at most 1 MiB.");
    return inspect(new Uint8Array(image), "The emitted program", program);
}

export function execute(bytes, input) {
    const n = argument(input);
    const module = programModule(bytes);
    let pair;
    try { pair = new WebAssembly.Instance(module).exports.run(n); }
    catch { throw new Error("The emitted Wasm trapped before returning a Give status."); }
    return checkedPair(pair);
}
