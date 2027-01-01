// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the same JavaScript adapter and import-free programs used by the page.
import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {pathToFileURL} from "node:url";
import {checkSourceHelpers} from "./source-helpers.mjs";

const options = process.argv.slice(2);
const batchesOnly = options.at(-1) === "--batches";
if (batchesOnly) options.pop();
const [work, compiler, host, backend, variant] = options;
const read = name => readFileSync(join(work, name));
async function targets(name) {
    if (!backend) return [];
    const {instantiateBrowserWasm} = await import(pathToFileURL(join(backend, "BrowserWasm.mjs")));
    const {createWasmCompiler} = await import(pathToFileURL(join(compiler, "compiler.mjs")));
    const compiled = createWasmCompiler(instantiateBrowserWasm, read(name + "/compiler.wasm"), read(name + "/offset.wasm"));
    const result = [compiled];
    if (variant === "--standalone") {
        const {createStandaloneCompiler} = await import(pathToFileURL(join(backend, "BrowserWasm.Standalone.mjs")));
        const module = new WebAssembly.Module(read(name + "/give-compiler.wasm"));
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        const run = createStandaloneCompiler(module);
        assert.throws(() => run("\ud800"), TypeError);
        assert.throws(() => run("\udc00"), TypeError);
        result.push(run);
    }
    return result;
}
const {createCompiler} = await import(pathToFileURL(join(compiler, "host.mjs")));
const {loadProgram} = await import(pathToFileURL(join(compiler, "playground.mjs")));

const exportsOf = name => new WebAssembly.Instance(new WebAssembly.Module(read(name))).exports;
const reference = exportsOf("reference/GiveConsole.wasm");
const digit = exportsOf("digit/GiveConsole.wasm");
const integers = exportsOf("integers.wasm");

const bounds = new Set([-2147483648, 2147483647]);
for (let n = -256; n <= 256; n++) bounds.add(n);
for (const shift of [6, 13, 20, 27])
    for (const side of [-1, 1])
        for (const delta of [-1, 0, 1]) bounds.add(side * (2 ** shift) + delta);
for (const n of bounds) {
    const expected = [0, (n & 127) | (n < -64 || n > 63 ? 128 : 0)];
    assert.deepEqual(reference.run(n), expected);
    assert.deepEqual(digit.run(n), expected);
}
console.log("PASS", bounds.size, "signed digit comparisons in both ConsoleWasm modules");

// Independently encode lengths using division. Offsets use JS UTF-16 indices.
function length(n) {
    const bytes = [];
    do {
        const next = Math.floor(n / 128);
        bytes.push((n % 128) + (next ? 128 : 0));
        n = next;
    } while (n);
    return Buffer.from(bytes);
}
function field(bytes) {
    return Buffer.concat([length(bytes.length), bytes]);
}

if (!batchesOnly) {
    const original = JSON.parse(read("original.json"));
    const control = createCompiler(original, reference, integers);
    const compile = createCompiler(original, digit, integers);
    const report = createCompiler(JSON.parse(read("reply.json")), digit, integers);
    const compilerTargets = await targets("original");
    await checkSourceHelpers([compile, ...compilerTargets], loadProgram, bounds);
    const replyTargets = await targets("reply");
    const cases = [];
    function program(source, args, value, status = 0) {
        cases.push({source, args, value, status, offset: -1});
    }
    function refusal(source, offset) {
        cases.push({source, offset});
    }
    for (const n of [-2147483648, -134217729, -8193, -65, -64, -1, 0, 63, 64, 8192, 134217728, 2147483647])
        program("int main(){ return " + n + "; }", [], n);
    program(readFileSync(join(compiler, "Example.gv"), "utf8"), [3, 4], 25);
    program("// 🎸\r\nint main(int x) { return x + 1; }", [41], 42);
    program("int main(int x) { return x + 1; }", [2147483647], 0, 1);
    program("int main(int x) { return 7 / x; }", [0], 0, 2);
    program("int main(int x) { return 1 << x; }", [32], 0, 3);
    for (const source of ["", "// 🎸", "// e\u0301\r\n", "\n\n", "/* 🎸 */\r"]) refusal(source, source.length);
    for (const prefix of ["", "// 🎸\r\n", "/* e\u0301🎸 */", "// comment\r", "// " + "文".repeat(130) + "\n"])
        for (const bad of ["@", "🎸"]) {
            const before = prefix + "int main(){return ";
            refusal(before + bad + ";}", before.length);
        }

    const mixed = "a\u{1f3b8}e\u0301";
    program('int main(){return Length("' + mixed + '")*10 + CodePointCount("' + mixed + '");}', [], 54);
    program('int main(){return CodePointAt("\\uD83C\\uDFB8",0);}', [], 0x1f3b8);
    const readScalar = 'int main(int i){return CodePointAt("' + mixed + '",i);}';
    program(readScalar, [1], 0x1f3b8);
    program(readScalar, [3], 0x301);
    program(readScalar, [4], 0, 3);
    program(readScalar, [-1], 0, 3);
    program('int main(){return Length("");}', [], 0);
    // Count UTF-16 units in the original spelling up to the offending backslash.
    for (const content of ["bad", "", mixed, "\\uD83C\\uDFB8", "\\\\"]) {
        const before = "// " + mixed + '\r\nint main(){return Length("' + content;
        for (const escape of ["\\uD83C", "\\uDFB8", "\\uD83C\\u0042", "\\q"])
            refusal(before + escape + '");}', before.length);
    }

    function expectedPacket(source, offset, bytes) {
        if (offset === -1) return Buffer.concat([Buffer.of(1), field(bytes)]);
        const starts = [0];
        for (const term of source.matchAll(/\r\n?|\n/g))
            if (term.index + term[0].length <= offset) starts.push(term.index + term[0].length);
        const row = source.slice(starts.at(-1)).split(/\r\n?|\n/, 1)[0];
        const glyph = offset === source.length ? "" : String.fromCodePoint(source.codePointAt(offset));
        const body = Buffer.concat([length(offset), length(starts.length - 1), length(offset - starts.at(-1)),
            field(Buffer.from(row)), field(Buffer.from(glyph))]);
        return Buffer.concat([Buffer.of(0), field(body)]);
    }

    const requests = [], expected = new Map();
    for (const {source, offset, args, value, status} of cases) {
        const result = compile(source);
        assert.deepEqual(result, control(source), source);
        for (const emit of compilerTargets) assert.deepEqual(emit(source), result, source);
        assert.equal(result.offset, offset, source);
        const bytes = Buffer.from(result.bytes);
        if (offset === -1) {
            const app = await loadProgram(bytes);
            const got = app.evaluate(...args);
            assert.deepEqual([got.status, got.value], [status, value], source);
            if (status) assert.throws(() => app.main(...args), WebAssembly.RuntimeError);
            else assert.equal(app.main(...args), value);
            assert.equal(WebAssembly.validate(bytes.subarray(0, -1)), false);
        } else assert.equal(bytes.length, 0);
        const packet = expectedPacket(source, offset, bytes);
        for (const emit of [report, ...replyTargets]) {
            const framed = emit(source);
            assert.equal(framed.offset, -1);
            assert.deepEqual(Buffer.from(framed.bytes), packet, source);
        }
        const id = String(requests.length);
        requests.push(JSON.stringify({id, entry: "Browser.main", args: [source]}));
        expected.set(id, packet.toString("base64"));
    }
    const refusals = cases.filter(c => c.offset >= 0).length;
    console.log("PASS", cases.length - refusals, "compiled programs,", refusals, "source refusals and",
        cases.length, "byte-exact framed replies on", compilerTargets.length + 1, "browser paths");

    checkManaged("reply", requests, expected);
}

function checkManaged(name, requests, expected) {
    for (const mode of [["--checked"], ["--workers", "2"]]) {
        const run = spawnSync("dotnet", [host, "--serve", join(work, name + ".json"), ...mode],
            {encoding: "utf8", windowsHide: true, input: requests.join("\n") + "\n", timeout: 300000});
        if (run.error) throw run.error;
        assert.equal(run.status, 0, run.stderr);
        const remaining = new Map(expected);
        for (const line of run.stdout.trim().split(/\r?\n/)) {
            const reply = JSON.parse(line);
            assert(remaining.has(reply.id), reply.id);
            assert.deepEqual(reply, {id: reply.id, value: remaining.get(reply.id),
                failure: null, calls: [], publication: null});
            remaining.delete(reply.id);
        }
        assert.equal(remaining.size, 0);
        console.log("PASS", expected.size, name, "matching managed replies", ...mode);
    }
}

// The application owns its field grammar. Use arithmetic on the signed
// quotient to determine the last group independently of the Give code.
function signed(value) {
    const output = [];
    for (;;) {
        const next = Math.floor(value / 128);
        const low = value - next * 128;
        const done = next === 0 && low < 64 || next === -1 && low >= 64;
        output.push(low + (done ? 0 : 128));
        if (done) return Buffer.from(output);
        value = next;
    }
}
const batches = [];
for (const source of ["", "-0", "0001|-0001", "-2147483648|2147483647", "-65|-64|-1|0|63|64|127|128",
    Array.from(bounds).join("|"), Array(1024).fill("1").join("|"), Array(4096).fill("1").join("|"),
    Array.from({length: 257}, (_, i) => String(127 - i)).join("|")]) {
    const words = source === "" ? [] : source.split("|").map(x => signed(Number(x)));
    batches.push([source, Buffer.concat([Buffer.of(42), field(Buffer.concat(words))])]);
}
for (const [source, index] of [["-", 1], ["|", 0], ["1|", 2], ["0||2", 2], ["+1", 0], ["12|--3", 4],
    ["2147483648", 9], ["-2147483649", 10], ["99|0.25", 4], ["1|2\n", 3], ["1|\u0661", 2],
    ["-2|1\u{1f3b8}", 4], ["0|".repeat(256) + "x", 512]])
    batches.push([source, Buffer.concat([Buffer.of(0), field(length(index))])]);

// An independent little-endian image for each scalar. Repeat enough mixed
// input to cross group boundaries and frame both direct and nested results.
const bulk = [];
for (const text of ["", "\0", "a".repeat(255), "b".repeat(256), "\u{1f3b8}".repeat(257),
    "1".repeat(1024), "a".repeat(4096), "\0\u{1f3b8}e\u0301\u{10ffff}".repeat(1024)]) {
    const codes = Array.from(text, symbol => symbol.codePointAt(0));
    const words = Buffer.alloc(codes.length * 4);
    codes.forEach((code, i) => words.writeUInt32LE(code, i * 4));
    const encoded = Buffer.concat(codes.map(length));
    const split = Math.min(words.length, 1024);
    if (words.length) bulk.push(["R" + text, words]);
    bulk.push(["F" + text, field(words)],
        ["N" + text, Buffer.concat([Buffer.of(3), field(field(words))])],
        ["P" + text, Buffer.concat([Buffer.of(85), words])],
        ["M" + text, length(words.length)],
        ["C" + text, Buffer.concat([Buffer.of(4), field(encoded)])],
        ["S" + text, Buffer.concat([field(words.subarray(0, split)), words.subarray(split)])]);
}

const literals = [];
for (const source of ["", "\0", "a\r\nb", "e\u0301", "\ufeff", "\ud7ff\ue000", "\u{10ffff}",
    "\u{1f3b8}".repeat(16), "a\u{1f3b8}".repeat(128) + "z"]) {
    const scalars = Array.from(source, c => c.codePointAt(0));
    const data = Buffer.alloc(12 + 4 * scalars.length);
    data.writeUInt32BE(0x11002233);
    [source.length, scalars.length, ...scalars].forEach((n, i) => data.writeUInt32LE(n, 4 * (i + 1)));
    // The test entry returns the compiler's bytes followed by the library's.
    literals.push([source, Buffer.concat([data, data])]);
}

const groups = [["batch", batches], ["bulk", bulk]];
if (!batchesOnly) groups.push(["literal", literals]);
for (const [name, examples] of groups) {
    const run = createCompiler(JSON.parse(read(name + ".json")), digit, integers);
    const implementations = [run, ...await targets(name)];
    const inputs = [], outputs = new Map();
    for (const [source, packet] of examples) {
        for (const emit of implementations) {
            const result = emit(source);
            assert.equal(result.offset, -1);
            assert.deepEqual(Buffer.from(result.bytes), packet, name + " " + source.slice(0, 40));
        }
        const id = String(inputs.length);
        inputs.push(JSON.stringify({id, entry: "Browser.main", args: [source]}));
        outputs.set(id, packet.toString("base64"));
    }
    console.log("PASS", examples.length, name, "checks on", implementations.length, "browser paths");
    checkManaged(name, inputs, outputs);
}
