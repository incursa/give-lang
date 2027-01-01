// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Value storage and checked primitives for modules emitted by BrowserWasm.
// No source parser, operation graph or compilation service is needed here.
const encoder = new TextEncoder();
const decoder = new TextDecoder("utf-8", {fatal: true, ignoreBOM: true});
const limit = 1 << 20;
const headerSize = 44;

class Failure {
    constructor(status) { this.status = status; }
}
function fail(status) { throw new Failure(status); }
function check(condition, status = 5) { if (!condition) fail(status); }
function size(n) { check(n >= 0 && n <= limit); return n; }
function scalar(n) {
    check(Number.isInteger(n) && n >= 0 && n <= 0x10ffff && !(n >= 0xd800 && n <= 0xdfff));
    return n;
}
function validateText(s) {
    check(typeof s === "string");
    size(s.length);
    for (let i = 0; i < s.length; i++) {
        const n = scalar(s.codePointAt(i));
        if (n > 0xffff) i++;
    }
    return s;
}
function decode(bytes) {
    try { return decoder.decode(bytes); }
    catch (error) { if (error instanceof TypeError) fail(5); throw error; }
}
function fromBase64(data) {
    return Uint8Array.from(atob(data), c => c.charCodeAt(0));
}
function base64(value) {
    const bytes = raw(value);
    size(Math.ceil(bytes.length / 3) * 4);
    let binary = "";
    for (let i = 0; i < bytes.length; i += 8192)
        binary += String.fromCharCode(...bytes.subarray(i, i + 8192));
    return btoa(binary);
}
function view(bytes) {
    return new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
}
function range(index, count) { check(index >= 0 && index < count, 3); return index; }

// A binding can outlive the call that created it. Only the private Wasm
// function table can execute a captured producer. Drop its frame once read.
class Capture {
    constructor(owner, target, id) { this.owner = owner; this.target = target; this.id = id; }
}
class Product {
    constructor(n) { this.cells = Array(n); }
}
function read(owner, i) {
    const cell = (owner instanceof Product ? owner.cells : owner)[i];
    return cell instanceof Capture && cell.owner === null ? cell.value : cell ?? null;
}

// An edited typed column shares immutable pages with its predecessor.
// Materialize the canonical bytes only at a byte operation or publication.
const pageSize = 32;
const fixed = {int: 4, char: 4, bool: 1};
function cellSize(port, value) {
    if (Object.hasOwn(fixed, port)) return fixed[port];
    return 4 + (port === "text" ? encoder.encode(value).length : value.length);
}
class Column {
    constructor(port, header, pages, count, length) {
        this.port = port;
        this.header = header;
        this.pages = pages;
        this.count = count;
        this.length = size(length);
    }
    at(i) {
        range(i, this.count);
        return this.pages[Math.floor(i / pageSize)][i % pageSize];
    }
    edit(i, value, append) {
        const old = append ? 0 : cellSize(this.port, this.at(i));
        const length = size(this.length - old + cellSize(this.port, value));
        const pages = this.pages.slice();
        const block = Math.floor(i / pageSize);
        const page = pages[block]?.slice() ?? [];
        page[i % pageSize] = value;
        pages[block] = page;
        return new Column(this.port, this.header, pages, this.count + Number(append), length);
    }
    encode() {
        const bytes = new Uint8Array(this.length);
        bytes.set(this.header);
        const words = view(bytes);
        words.setInt32(40, this.count, true);
        let at = headerSize;
        for (const page of this.pages) for (const item of page) {
            if (this.port === "bool") bytes[at++] = item;
            else if (this.port === "int" || this.port === "char") {
                words.setInt32(at, item, true);
                at += 4;
            } else {
                const data = this.port === "text" ? encoder.encode(item) : raw(item);
                words.setInt32(at, data.length, true);
                bytes.set(data, at + 4);
                at += 4 + data.length;
            }
        }
        return bytes;
    }
}
function raw(value) { return value instanceof Column ? value.encode() : value; }

function readColumn(port, header, bytes) {
    check(bytes.length >= headerSize && bytes.length <= limit);
    for (let i = 0; i < 40; i++) check(bytes[i] === header[i]);
    const words = view(bytes), count = words.getInt32(40, true);
    const width = fixed[port] ?? 4;
    check(count >= 0 && count * width <= bytes.length - headerSize);
    const pages = [];
    let at = headerSize;
    for (let i = 0; i < count; i++) {
        if (i % pageSize === 0) pages.push([]);
        check(at + width <= bytes.length);
        let value;
        if (port === "bool") {
            value = bytes[at++];
            check(value <= 1);
        } else {
            value = words.getInt32(at, true);
            at += 4;
            if (port === "char") scalar(value);
            else if (port === "text" || port === "bytes") {
                check(value >= 0 && value <= bytes.length - at);
                const data = bytes.subarray(at, at + value);
                at += value;
                value = port === "text" ? decode(data) : data;
            }
        }
        pages.at(-1).push(value);
    }
    check(at === bytes.length);
    return new Column(port, header, pages, count, bytes.length);
}

function bindColumns(host, headers) {
    const parsed = new WeakMap();
    for (const [port, encoded] of Object.entries(headers)) {
        if (!["int", "bool", "char", "text", "bytes"].includes(port)) throw new TypeError("Unknown column port");
        const header = fromBase64(encoded);
        if (header.length !== headerSize) throw new TypeError("Invalid column header");
        function column(value) {
            if (value instanceof Column) {
                check(value.port === port);
                return value;
            }
            if (!parsed.has(value)) parsed.set(value, readColumn(port, header, value));
            const result = parsed.get(value);
            check(result.port === port);
            return result;
        }
        host["ColumnCount." + port] = input => column(input).count;
        host["ColumnGet." + port] = (input, i) => column(input).at(i);
        host["ColumnSet." + port] = (input, i, value) => column(input).edit(i, value, false);
        host["ColumnAppend." + port] = (input, value) => {
            const source = column(input);
            return source.edit(source.count, value, true);
        };
    }
}

function inputCell(port, value) {
    switch (port) {
        case "text": return validateText(value);
        case "bytes":
            check(value instanceof Uint8Array);
            size(value.length);
            return new Uint8Array(value);
        case "int": check(Number.isInteger(value) && (value | 0) === value); return value;
        case "bool": check(typeof value === "boolean"); return Number(value);
        case "char": return scalar(value);
        default: throw new TypeError("Unknown input port");
    }
}

// The public function takes ordinary JavaScript values and returns a Give
// status with one result. Host exhaustion is separate from a value failure.
export function instantiateBrowserWasm(image, {maxFrames = 1 << 20} = {}) {
    if (!Number.isSafeInteger(maxFrames) || maxFrames < 1) throw new RangeError("Invalid frame budget");
    const module = image instanceof WebAssembly.Module ? image : new WebAssembly.Module(image);
    const sections = WebAssembly.Module.customSections(module, "give.browser.values");
    const exports = WebAssembly.Module.exports(module);
    if (sections.length !== 1 || exports.length !== 1 || exports[0].name !== "run" || exports[0].kind !== "function")
        throw new TypeError("Expected a browser entry module");
    const values = JSON.parse(decoder.decode(sections[0]));
    const ports = ["int", "char", "bool", "text", "bytes"];
    if (values.limit !== limit || values.maxCount !== limit - headerSize ||
        !ports.includes(values.output) || !values.inputs.every(type => ports.includes(type)))
        throw new TypeError("Invalid browser entry signature");
    const literals = values.bytes.map(fromBase64);
    const batchDepth = 32;
    let remaining, cachedText, offsets, depth, lastCapture, boundary;
    // Keep only the most recent scalar index. Text slices count scalar
    // positions, while Length and diagnostic offsets count UTF-16 units.
    function positions(text) {
        if (text !== cachedText) {
            cachedText = text;
            offsets = [0];
            for (let i = 0; i < text.length;) {
                i += text.codePointAt(i) > 0xffff ? 2 : 1;
                offsets.push(i);
            }
        }
        return offsets;
    }
    const host = Object.assign(Object.create(null), {
        frame() {
            if (remaining-- <= 0) throw new RangeError("Browser entry frame budget exceeded");
            return [];
        },
        product: n => new Product(n),
        fields: x => x instanceof Product ? x.cells.length : 0,
        next: (stop, state) => [stop, state],
        read,
        write(owner, i, value) { (owner instanceof Product ? owner.cells : owner)[i] = value; },
        capture(frame, slot, target) { return read(frame, slot) ?? new Capture(frame, target, ++lastCapture); },
        target: x => x instanceof Capture ? x.target : -1,
        // Suspend only references that already existed on entering this
        // batch. A new call or iteration needs its own live frame. Completed
        // producers stay cached, so resuming cannot repeat their work.
        defer(x) {
            // Match the standalone compiler. Leave room for fresh call
            // arguments to reach an older capture on this same batch.
            if (depth < batchDepth / 2) return 0;
            if (x.id <= boundary) throw x;
            return Number(depth >= batchDepth);
        },
        resolve(x, force) {
            const outer = boundary;
            const pending = [x];
            try {
                while (pending.length) {
                    depth = 0;
                    boundary = lastCapture;
                    try {
                        const result = force(pending.at(-1));
                        pending.pop();
                        if (!pending.length) return result;
                    } catch (dependency) {
                        if (!(dependency instanceof Capture)) throw dependency;
                        pending.push(dependency);
                    }
                }
            } finally {
                depth = batchDepth;
                boundary = outer;
            }
        },
        owner(x) { depth++; return x.owner; },
        remember(x, value) { depth--; x.owner = null; x.value = value; return value; },
        integer: x => x,
        box: n => n,
        character: scalar,
        fail,
        text: i => values.text[i],
        bytes: i => literals[i],
        textEqual: (a, b) => Number(a === b),
        Length: s => s.length,
        Concat(a, b) { size(a.length + b.length); return a + b; },
        CodePoint(n) {
            check(n >= 0 && n <= 0x10ffff && !(n >= 0xd800 && n <= 0xdfff), 3);
            return String.fromCodePoint(n);
        },
        CodePointCount: s => positions(s).length - 1,
        CodePointAt(s, i) {
            const map = positions(s);
            return s.codePointAt(map[range(i, map.length - 1)]);
        },
        CodePointRange(s, first, end) {
            const map = positions(s);
            check(first >= 0 && first <= end && end < map.length, 3);
            return s.slice(map[first], map[end]);
        },
        FormatInt: n => String(n),
        ParseInt(s) {
            const n = Number(s);
            check((n | 0) === n && String(n) === s);
            return n;
        },
        Trim: s => s.trim(),
        Utf8(s) { const data = encoder.encode(s); size(data.length); return data; },
        DecodeUtf8: data => decode(raw(data)),
        Unhex(s) {
            check(s.length % 2 === 0 && !/[^0-9a-fA-F]/.test(s));
            return Uint8Array.from({length: s.length / 2}, (_, i) => parseInt(s.slice(i * 2, i * 2 + 2), 16));
        },
        Hex(data) {
            size(data.length * 2);
            return Array.from(raw(data), n => n.toString(16).padStart(2, "0")).join("");
        },
        Byte(n) { check(n >= 0 && n < 256, 1); return Uint8Array.of(n); },
        Base64: base64,
        Unbase64(s) {
            let bytes;
            try { bytes = fromBase64(s); }
            catch (error) { if (error.name === "InvalidCharacterError") fail(5); throw error; }
            check(base64(bytes) === s);
            return bytes;
        },
        ByteAt(data, index) {
            check(index >= 0 && index < data.length);
            return raw(data)[index];
        },
        ReplaceByte(data, index, value) {
            check(index >= 0 && index < data.length);
            check(value >= 0 && value < 256, 1);
            const copy = raw(data).slice();
            copy[index] = value;
            return copy;
        },
        ByteCount: data => data.length,
        Slice(data, start, length) {
            check(start >= 0 && length >= 0 && length <= data.length - start, 3);
            return raw(data).subarray(start, start + length);
        },
        ConcatBytes(a, b) {
            const result = new Uint8Array(size(a.length + b.length));
            result.set(raw(a)); result.set(raw(b), a.length);
            return result;
        },
        CountAppend(n, capacity) {
            check(n >= 0 && n < capacity && capacity <= values.maxCount);
            return n + 1;
        },
        CountReplace(n, i) {
            check(n >= 0 && n <= values.maxCount);
            range(i, n);
            return n;
        }
    });
    bindColumns(host, values.columns);
    for (const item of WebAssembly.Module.imports(module))
        if (item.module !== "give" || item.kind !== "function" || !Object.hasOwn(host, item.name))
            throw new TypeError("Unsupported browser entry import");
    const {run} = new WebAssembly.Instance(module, {give: host}).exports;
    return (...args) => {
        try {
            check(args.length === values.inputs.length);
            remaining = maxFrames;
            depth = lastCapture = boundary = 0;
            const frame = host.frame();
            for (let i = 0; i < args.length; i++) frame[i + 1] = inputCell(values.inputs[i], args[i]);
            let value = run(frame);
            if (values.output === "bytes") value = new Uint8Array(raw(value));
            if (values.output === "bool") value = value !== 0;
            return {status: 0, value};
        } catch (error) {
            if (!(error instanceof Failure)) throw error;
            return {status: error.status, value: null};
        } finally {
            cachedText = offsets = undefined;
        }
    };
}
