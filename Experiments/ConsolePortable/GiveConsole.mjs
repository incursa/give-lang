// Synchronous Node host for compiled Give Console modules. The module
// contains the program. This file supplies the same text and stream
// primitives to every application. It never loads a plan or compiler.
import { readFileSync, readSync, realpathSync, writeSync } from "node:fs";
import { pathToFileURL } from "node:url";

const limit = 1 << 20;
const decoder = new TextDecoder("utf-8", {fatal: true, ignoreBOM: true});
const errors = ["", "Overflow", "DivisionByZero", "Bounds", "Contract", "InvalidValue",
    "Console read failed.", "Console write failed."];
const invalid = Symbol("InvalidValue");
const bounds = Symbol("Bounds");

function send(fd, text) {
    const bytes = Buffer.from(text);
    for (let p = 0; p < bytes.length;) {
        let written;
        try { written = writeSync(fd, bytes, p, bytes.length - p); }
        catch (error) { if (error.code === "EINTR") continue; throw error; }
        if (!written) throw new Error("Console write made no progress.");
        p += written;
    }
}

function input() {
    const one = Buffer.alloc(1);
    for (;;) {
        try { return readSync(0, one, 0, 1) ? one[0] : -1; }
        catch (error) { if (error.code !== "EINTR") throw error; }
    }
}

function parse(text) {
    const n = Number(text);
    if ((n | 0) !== n || String(n) !== text) throw invalid;
    return n;
}

// Give positions count Unicode scalars. JS slice offsets count UTF-16 units.
function advance(value, offset, count) {
    if (count < 0 || count > value.length - offset) throw bounds;
    for (let i = 0; i < count; i++) {
        if (offset >= value.length) throw bounds;
        offset += value.codePointAt(offset) > 0xffff ? 2 : 1;
    }
    return offset;
}

const colors = new Set(["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"]);
function validateStyle(message, style) {
    if (/[\x00-\x1f\x7f-\x9f]/.test(message) || !style.length || style.length > 64) throw invalid;
    if (style === "plain") return;
    const used = new Set();
    for (const word of style.split(" ")) {
        let key = word;
        if (word !== "bold" && word !== "underline") {
            const background = word.startsWith("on-");
            if (!colors.has(background ? word.slice(3) : word)) throw invalid;
            key = background ? "background" : "foreground";
        }
        if (used.has(key)) throw invalid;
        used.add(key);
    }
}

function synchronous(value) {
    if (typeof value?.then === "function") {
        Promise.resolve(value).catch(() => {});
        throw new TypeError("Console streams must complete synchronously.");
    }
    return value;
}

function streams(read, write) {
    let pending, cr = false;
    function byte() {
        const value = synchronous(read());
        if (!Number.isInteger(value) || value < -1 || value > 255)
            throw new TypeError("Console read must return a byte or -1.");
        return value;
    }
    function peek() {
        if (pending !== undefined) return pending;
        let b = byte();
        if (cr && b === 10) b = byte();
        cr = b === 13;
        if (b < 128) return pending = cr ? 10 : b;
        if (b < 194 || b > 244) throw invalid;
        const data = new Uint8Array(b < 224 ? 2 : b < 240 ? 3 : 4);
        data[0] = b;
        for (let j = 1; j < data.length; j++) {
            const next = byte();
            if (next < 128 || next > 191 || (j === 1 && (
                b === 224 && next < 160 || b === 237 && next > 159 ||
                b === 240 && next < 144 || b === 244 && next > 143))) throw invalid;
            data[j] = next;
        }
        return pending = decoder.decode(data).codePointAt(0);
    }
    function take() {
        const n = peek();
        if (n !== -1) pending = undefined;
        return n;
    }
    function line() {
        const parts = [];
        let bytes = 0, text = "";
        for (;;) {
            const n = take();
            if (n === -1 && !bytes) throw invalid;
            if (n === 10 || n === -1) return parts.join("") + text;
            bytes += n < 128 ? 1 : n < 2048 ? 2 : n < 65536 ? 3 : 4;
            if (bytes > limit) throw invalid;
            text += String.fromCodePoint(n);
            if (text.length >= 4096) { parts.push(text); text = ""; }
        }
    }
    // A required I/O error survives a recovery of another operand.
    function result(fn, code = 5) {
        return (...args) => {
            try { return [0, fn(...args)]; }
            catch (error) {
                if (error === bounds) return [3, 0];
                if (error === invalid) return [5, 0];
                if (code === 5) throw error;
                return [code * 257, 0];
            }
        };
    }
    // This host supplies plain synchronous streams. Validate even when no
    // style will be rendered, before performing the single ordered write.
    const output = newline => result((message, style) => {
        if (style !== undefined) validateStyle(message, style);
        synchronous(write(newline ? message + "\n" : message));
        return 0;
    }, 7);
    return {
        Read: result(take, 6), HasLine: result(() => +(peek() !== -1), 6),
        ReadLine: result(line, 6),
        Write: output(false), WriteLine: output(true),
        WriteStyled: output(false), WriteLineStyled: output(true),
        SupportsStyle: result(() => 0), SupportsColor: result(() => 0), IsInteractive: result(() => 0),
        ParseInt: result(parse), FormatInt: result(n => String(n)),
        Length: result(text => text.length), Same: result((x, y) => +(x === y)),
        Trim: result(value => value.trim()),
        CodePoint: result(n => {
            if (n < 0 || n > 0x10ffff || n >= 0xd800 && n <= 0xdfff) throw bounds;
            return String.fromCodePoint(n);
        }),
        CodePointCount: result(value => {
            let count = 0;
            for (const _ of value) count++;
            return count;
        }),
        CodePointAt: result((value, index) => {
            const offset = advance(value, 0, index);
            if (offset === value.length) throw bounds;
            return value.codePointAt(offset);
        }),
        CodePointRange: result((value, first, end) => {
            const start = advance(value, 0, first);
            return value.slice(start, advance(value, start, end - first));
        }),
        Concat: result((x, y) => {
            if (x.length + y.length > limit) throw invalid;
            return x + y;
        })
    };
}

const i32 = 0x7f, text = 0x6f;
// Every operation returns an i32 status followed by its value.
const signatures = {
    literal: [text, i32, i32], Read: [i32], HasLine: [i32], ReadLine: [text],
    Write: [i32, text], WriteLine: [i32, text], ParseInt: [i32, text],
    WriteStyled: [i32, text, text], WriteLineStyled: [i32, text, text],
    SupportsStyle: [i32], SupportsColor: [i32], IsInteractive: [i32],
    FormatInt: [text, i32], Length: [i32, text], Same: [i32, text, text],
    Concat: [text, text, text], Trim: [text, text],
    CodePoint: [text, i32], CodePointCount: [i32, text],
    CodePointAt: [i32, text, i32], CodePointRange: [text, text, i32, i32]
};
const header = [0, 97, 115, 109, 1, 0, 0, 0];
const adapters = new Map();

// JS functions are otherwise assignable to any Wasm signature. Re-export
// through a typed import so the engine checks both sides without calling it.
function typed(fn, [value, ...args]) {
    const key = [value, ...args].join();
    if (!adapters.has(key)) {
        const type = [1, 0x60, args.length, ...args, 2, i32, value];
        adapters.set(key, new WebAssembly.Module(Uint8Array.of(...header, 1, type.length, ...type,
            2, 7, 1, 1, 104, 1, 102, 0, 0, // import h.f
            7, 5, 1, 1, 102, 0, 0)));      // export f
    }
    return new WebAssembly.Instance(adapters.get(key), {h: {f: fn}}).exports.f;
}

const page = 65536, maxPages = 128;

// The engine has validated this private byte snapshot. Inspect the original
// layout before instantiation, including sections absent from Module.exports.
function layout(bytes) {
    let pos = header.length, pages = 0, length = 0;
    function unsigned() {
        let n = 0, scale = 1, b;
        do {
            b = bytes[pos++];
            n += (b & 127) * scale;
            scale *= 128;
        } while (b & 128);
        return n;
    }
    while (pos < bytes.length) {
        const id = bytes[pos++], size = unsigned(), end = pos + size;
        if (id === 8) throw new TypeError("Console Wasm cannot have a start function.");
        if (id === 5) {
            if (unsigned() !== 1 || unsigned() !== 1 || !(pages = unsigned()) ||
                pages > maxPages || unsigned() !== pages || pos !== end)
                throw new TypeError("Expected one fixed Console Wasm memory of 1..128 pages.");
        }
        if (id === 11) {
            if (unsigned() !== 1 || unsigned() !== 0 || bytes[pos++] !== 0x41 ||
                bytes[pos++] !== 0 || bytes[pos++] !== 11 || (length = unsigned()) !== end - pos)
                throw new TypeError("Expected a single Console Wasm literal segment starting at zero.");
        }
        pos = end;
    }
    if (pages && pages !== Math.max(1, Math.ceil(length / page)) || !pages && length)
        throw new TypeError("Console Wasm memory does not match its literal segment.");
    return {pages, length};
}

// A precompiled Module exposes no data section. Match the memory against
// its current page count as both limits, without attempting to grow it.
function fixedMemory(memory) {
    const pages = memory.buffer.byteLength / page;
    if (!pages || pages > maxPages) throw new TypeError("Invalid Console Wasm memory size.");
    const count = pages === 128 ? [128, 1] : [pages];
    const binding = [1, 1, 104, 1, 109, 2, 1, ...count, ...count]; // import h.m
    const check = new WebAssembly.Module(Uint8Array.of(...header, 2, binding.length, ...binding));
    try { new WebAssembly.Instance(check, {h: {m: memory}}); }
    catch { throw new TypeError("Expected fixed, unshared Console Wasm memory."); }
}

// read returns a byte or -1. write consumes one complete write before
// returning. Supply trusted bytes for full layout checks, or a trusted Module.
export function bind(artifact, read = input, write = text => send(1, text)) {
    let module = artifact, storage;
    if (artifact instanceof Uint8Array || artifact instanceof ArrayBuffer) {
        const bytes = artifact instanceof Uint8Array ? new Uint8Array(artifact) : new Uint8Array(artifact.slice(0));
        module = new WebAssembly.Module(bytes);
        storage = layout(bytes);
    }
    const give = Object.create(null), ops = streams(read, write);
    let instance, literals;
    ops.literal = (at, count) => {
        if (at < 0 || count < 0 || count > limit || at > literals.length - count)
            throw new RangeError("Console Wasm literal is out of bounds.");
        try { return [0, decoder.decode(literals.subarray(at, at + count))]; }
        catch { throw new TypeError("Invalid Console Wasm literal UTF-8."); }
    };
    for (const {module: owner, name, kind} of WebAssembly.Module.imports(module)) {
        if (owner !== "give" || kind !== "function" || !Object.hasOwn(signatures, name))
            throw new TypeError("Unexpected Console Wasm import " + owner + "." + name);
        if (give[name]) throw new TypeError("Duplicate Console Wasm import give." + name);
        const signature = signatures[name];
        give[name] = typed((...args) => {
            if (!instance) throw new TypeError("Console Wasm cannot call imports during initialization.");
            for (let i = 0; i < args.length; i++)
                if (signature[i + 1] === text && typeof args[i] !== "string")
                    throw new TypeError("Expected text for give." + name + " argument " + (i + 1));
            return ops[name](...args);
        }, signature);
    }
    const reads = give.Read || give.HasLine || give.ReadLine;
    if (reads && typeof read !== "function") throw new TypeError("Expected a Console read function.");
    if ((give.Write || give.WriteLine || give.WriteStyled || give.WriteLineStyled) && typeof write !== "function")
        throw new TypeError("Expected a Console write function.");
    const exports = WebAssembly.Module.exports(module);
    for (const {name, kind} of exports) {
        if (name === "run" && kind === "function" || name === "memory" && kind === "memory" && give.literal) continue;
        throw new TypeError("Unexpected Console Wasm export " + name);
    }
    if (!exports.some(e => e.name === "run")) throw new TypeError("Missing Console Wasm run export.");
    if (give.literal && !exports.some(e => e.name === "memory") ||
        storage && Boolean(storage.pages) !== Boolean(give.literal))
        throw new TypeError("Console Wasm literal import requires matching memory.");
    try { instance = new WebAssembly.Instance(module, {give}); }
    catch (error) {
        if (error instanceof WebAssembly.LinkError) throw new TypeError(error.message + " Check the Console Wasm import signature.");
        throw error;
    }
    const {run, memory} = instance.exports;
    if (memory) {
        if (!storage) fixedMemory(memory);
        literals = new Uint8Array(memory.buffer, 0, storage?.length).slice();
    }
    try { typed(run, run.length ? [i32, i32] : [i32]); }
    catch { throw new TypeError("Expected Console Wasm run signature () or (i32) returning (i32, i32)."); }
    if (reads && run.length) throw new TypeError("A Console argument cannot be combined with stream input.");
    if (run.length) return function(value) {
        if (arguments.length !== 1 || !Number.isInteger(value) || (value | 0) !== value)
            throw new TypeError("Expected one signed i32 argument.");
        return run(value);
    };
    return function() {
        if (arguments.length) throw new TypeError("This Console program takes no arguments.");
        return run();
    };
}

// Node resolves the module's symlinks, while argv can still contain e.g.
// /var on macOS. An imported host must never consume the caller's input.
function isMain() {
    if (typeof import.meta.main === "boolean") return import.meta.main;
    if (!process.argv[1]) return false;
    if (pathToFileURL(process.argv[1]).href === import.meta.url) return true;
    try {
        return pathToFileURL(realpathSync(process.argv[1])).href === import.meta.url;
    } catch {
        return false;
    }
}

if (isMain()) {
    try {
        const run = bind(readFileSync(new URL("GiveConsole.wasm", import.meta.url)));
        const args = process.argv.slice(2);
        if (args.length !== run.length)
            throw new Error(run.length ? "Supply one integer argument, or - to read it from stdin." : "This program takes no arguments.");
        if (args[0] === "-") {
            const bytes = [];
            for (let b; (b = input()) >= 0;) {
                if (bytes.length === 256) throw new Error("Expected at most 256 bytes of integer input.");
                bytes.push(b);
            }
            args[0] = Buffer.from(bytes).toString().replace(/^[ \t\r\n]+|[ \t\r\n]+$/g, "");
        }
        const [status, exit] = run(...args.map(text => {
            const n = Number(text);
            if (!/^[+-]?[0-9]+$/.test(text) || (n | 0) !== n)
                throw new Error("Expected a decimal int in range.");
            return n;
        }));
        if (status) throw new Error(errors[status] || "Unknown Console failure.");
        if (exit < 0 || exit > 125) throw new Error("Expected a Console exit status of 0 through 125.");
        process.exitCode = exit;
    } catch (error) {
        process.exitCode = 1;
        send(2, (error === invalid ? "Expected canonical signed 32-bit integer." : error.message) + "\n");
    }
}
