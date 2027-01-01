// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {execFileSync, spawnSync} from "node:child_process";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {fileURLToPath} from "node:url";
import {createStandaloneCompiler} from "../Library/BrowserWasm.Standalone.mjs";

const checks = fileURLToPath(new URL("./bin/Release/net10.0/NumericWasmChecks.dll", import.meta.url));
const limit = 1 << 20;
const invoke = (args, input) => execFileSync("dotnet", [checks, ...args], {input, maxBuffer: 64 << 20});
const lines = data => data.toString("utf8").trim().split(/\r?\n/).map(line => JSON.parse(line));

function validate(bytes) {
    assert.ok(WebAssembly.validate(bytes), "Expected a valid Wasm GC module");
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    assert.deepEqual(WebAssembly.Module.customSections(module, "give.browser.values"), []);
    return module;
}

function unit() {
    const models = lines(invoke(["--standalone-cases"]));
    let count = 0;
    const statuses = new Set(), entries = new Map();
    for (const {name, wasm, inputs: [input], output, vectors} of models) {
        const module = validate(Buffer.from(wasm, "base64"));
        assert.throws(() => createStandaloneCompiler(module), /import-free Give compiler/);
        assert.deepEqual(WebAssembly.Module.exports(module), [
            {name: "memory", kind: "memory"}, {name: "run", kind: "function"}
        ]);
        const {run, memory} = new WebAssembly.Instance(module).exports;
        entries.set(name, {run, memory});
        assert.equal(memory.buffer.byteLength, input === "text" ? 3 * limit : limit);
        assert.throws(() => memory.grow(1), RangeError);
        const view = new Uint8Array(memory.buffer);
        for (const {args: [arg], status, value} of vectors) {
            const bytes = input === "int" ? null : Buffer.from(arg, input === "text" ? "utf8" : "base64");
            view.fill(0xa5, 0, 512);
            if (bytes) view.set(bytes);
            const expected = output === "bytes" && !status ? Buffer.from(value, "base64") : null;
            const size = expected?.length ?? 0;
            const before = view.slice(0, Math.max(512, size + 1, bytes?.length ?? 0));
            assert.deepEqual(run(bytes?.length ?? arg), [status, expected?.length ?? value ?? 0], name);
            if (expected) before.set(expected);
            assert.deepEqual(view.subarray(0, before.length), before, name + " published outside the output");
            statuses.add(status);
            count++;
        }
        if (input !== "int") {
            assert.deepEqual(run(-1), [5, 0]);
            assert.deepEqual(run(view.byteLength + 1), [5, 0]);
        }
    }
    assert.deepEqual([...statuses].sort(), [0, 1, 2, 3, 4, 5]);
    const {run, memory} = entries.get("source-utf8");
    const view = new Uint8Array(memory.buffer);
    for (const invalid of [[0x80], [0xc1, 0x80], [0xc2], [0xc2, 65], [0xe0, 0x80, 0x80],
        [0xe2, 0x82], [0xed, 0xa0, 0x80], [0xf0, 0x80, 0x80, 0x80], [0xf4, 0x90, 0x80, 0x80], [0xf5], [0xff]]) {
        view.set(invalid);
        assert.deepEqual(run(invalid.length), [5, 0]);
        assert.deepEqual([...view.subarray(0, invalid.length)], invalid);
    }
    view.fill(97, 0, limit + 1);
    assert.deepEqual(run(limit + 1), [5, 0]);
    assert.deepEqual(run(limit), [0, limit]);
    const wide = Buffer.from("\u0800".repeat(limit));
    view.set(wide);
    assert.deepEqual(run(wide.length), [5, 0]);
    assert.deepEqual(view, Uint8Array.from(wide));
    const length = entries.get("source-length");
    new Uint8Array(length.memory.buffer).set(wide);
    assert.deepEqual(length.run(wide.length), [0, limit]);
    assert.deepEqual(run(0), [0, 0]);

    // Move the encoded payload by one byte so a missing write can't pass
    // by leaving the source in place. Cover every Unicode scalar against
    // the host UTF-8 encoder, including the ends of both scalar ranges.
    const packet = entries.get("source-payload");
    const window = new Uint8Array(packet.memory.buffer);
    function checkPacket(input) {
        window.set(input);
        window[input.length] = 0xa5;
        assert.deepEqual(packet.run(input.length), [0, input.length + 1]);
        assert.equal(window[0], input.length % 256);
        assert.ok(input.equals(window.subarray(1, input.length + 1)));
    }
    for (let start = 0; start < 0x110000; start += 0x800) {
        if (start === 0xd800) continue;
        const scalars = Array.from({length: 0x800}, (_, i) => start + i);
        checkPacket(Buffer.from(String.fromCodePoint(...scalars)));
    }
    checkPacket(Buffer.alloc(limit - 1, 0x41));
    window.fill(0x41, 0, limit);
    const full = window.slice();
    assert.deepEqual(packet.run(limit), [5, 0]);
    assert.deepEqual(window, full);
    checkPacket(Buffer.from("recovered"));

    checkByteSeries(entries);
    checkColumnPages(models, entries);

    // Check the complete input domain for each single byte and the
    // transitions between UTF-8 widths without round-tripping in the host.
    const hex = entries.get("hex-roundtrip");
    const octets = Uint8Array.from({length: 256}, (_, i) => i);
    const buf = new Uint8Array(hex.memory.buffer);
    buf.set(octets);
    assert.deepEqual(hex.run(octets.length), [0, octets.length]);
    assert.deepEqual(buf.subarray(0, 256), octets);
    assert.deepEqual(hex.run(limit / 2 + 1), [5, 0]);
    const encode = entries.get("encoded-base64"), decode = entries.get("unbase64");
    const source = new Uint8Array(encode.memory.buffer);
    const encoded = new Uint8Array(decode.memory.buffer);
    let seed = 13;
    for (const length of [0, 1, 2, 3, 4, 7, 63, 127, 128, 255, 256, 257, 4097, 3 * limit / 4]) {
        for (let i = 0; i < length; i++) {
            seed = Math.imul(seed, 1664525) + 1013904223;
            source[i] = seed >>> 24;
        }
        const original = Buffer.from(source.subarray(0, length));
        const expected = Buffer.from(original.toString("base64"), "ascii");
        assert.deepEqual(encode.run(length), [0, expected.length]);
        assert.ok(expected.equals(source.subarray(0, expected.length)));
        encoded.set(expected);
        assert.deepEqual(decode.run(expected.length), [0, length]);
        assert.ok(original.equals(encoded.subarray(0, length)));
    }
    const before = source.slice();
    assert.deepEqual(encode.run(3 * limit / 4 + 1), [5, 0]);
    assert.deepEqual(source, before);
    // A join can exceed the UTF-16 limit solely through its separator.
    const joined = entries.get("lines-join-limit");
    const joinView = new Uint8Array(joined.memory.buffer);
    joinView.fill(65, 0, limit);
    assert.deepEqual(joined.run(limit - 1), [0, limit]);
    assert.deepEqual(joined.run(limit), [5, 0]);
    assert.ok(joinView.subarray(0, limit).every(byte => byte === 65));
    assert.deepEqual(joined.run(0), [0, 1]);

    for (const [name, room, count] of [["lines-size", limit - 3, 2], ["lines-column-limit", limit - 52, 1]]) {
        const item = entries.get(name);
        const bytes = new Uint8Array(item.memory.buffer);
        bytes.fill(65, 0, room + 1);
        assert.deepEqual(item.run(room), [0, count]);
        assert.deepEqual(item.run(room + 1), [5, 0]);
        assert.ok(bytes.subarray(0, room + 1).every(b => b === 65));
        assert.deepEqual(item.run(0), [0, count]);
    }

    const rows = Array.from({length: 65536}, (_, i) => String((i * 7) % 4099));
    for (const [name, expected] of [["lines-Sort", [...rows].sort()], ["lines-Distinct", [...new Set(rows)]]]) {
        const lines = entries.get(name);
        const input = Buffer.from(rows.join("\r\n"));
        const output = Buffer.from(expected.join("\n"));
        const bytes = new Uint8Array(lines.memory.buffer);
        bytes.set(input);
        assert.deepEqual(lines.run(input.length), [0, output.length]);
        assert.ok(output.equals(bytes.subarray(0, output.length)));
        bytes.set(input);
        bytes[input.length] = 10;
        assert.deepEqual(lines.run(input.length + 1), [5, 0]);
        assert.ok(input.equals(bytes.subarray(0, input.length)));
    }
    const cil = models.filter(m => m.cil);
    for (const name of ["lines-Sort", "lines-Distinct", "lines-count", "lines-join",
        "lines-sort-alias", "format-length", "append-index",
        "column-branch-32", "column-branch-1024", "column-branch-32768", "column-operand-order"])
        assert.ok(cil.some(m => m.name === name), "Missing CIL comparison for " + name);
    console.log("PASS", models.length, "standalone modules,", count, "checked vectors and host boundary checks,",
        cil.length, "CIL models,", cil.reduce((n, m) => n + m.vectors.length, 0), "CIL vectors");
}

function checkColumnPages(models, entries) {
    const name = "column-append-page";
    const header = Buffer.from(models.find(m => m.name === name).vectors[0].args[0], "base64");
    const capacity = limit - header.length;
    const maximum = capacity / 4;
    const growing = entries.get("column-growth");
    assert.deepEqual(growing.run(maximum), [0, maximum - 1 + Math.floor(maximum / 2) + 45]);
    assert.deepEqual(growing.run(maximum + 1), [5, 0]);
    assert.deepEqual(growing.run(2), [0, 47]);
    const append = entries.get(name), edit = entries.get("column-update-page");
    const result = new Uint8Array(append.memory.buffer), updated = new Uint8Array(edit.memory.buffer);

    // Use a one-byte row to reach the final page. Every original row
    // must survive a root split and an edit at the opposite end.
    for (const count of [31, 32, 1023, 1024, 32767, 32768, capacity - 1, capacity]) {
        const input = Buffer.alloc(header.length + count);
        header.copy(input);
        input.writeInt32LE(count, header.length - 4);
        for (let i = 0; i < count; i++) input[header.length + i] = (i % 7 === 3 ? 1 : 0);
        result.set(input);
        if (count === capacity) {
            assert.deepEqual(append.run(input.length), [5, 0]);
            assert.ok(input.equals(result));
        } else {
            const extended = Buffer.concat([input, Buffer.of(1)]);
            extended.writeInt32LE(count + 1, header.length - 4);
            assert.deepEqual(append.run(input.length), [0, extended.length]);
            assert.ok(extended.equals(result.subarray(0, extended.length)));
        }
        updated.set(input);
        assert.deepEqual(edit.run(input.length), [0, input.length]);
        input[header.length] = 1;
        assert.ok(input.equals(updated.subarray(0, input.length)));
    }

    updated[updated.length - 1] = 2;
    const corrupt = updated.slice();
    assert.deepEqual(edit.run(limit), [5, 0]);
    assert.deepEqual(updated, corrupt);
    result.set(header);
    assert.deepEqual(append.run(header.length), [0, header.length + 1]);
}

function checkByteSeries(entries) {
    for (const name of ["packet-append", "packet-prepend"]) {
        const {run, memory} = entries.get(name);
        const size = 65537;
        assert.deepEqual(run(size), [0, size]);
        const output = new Uint8Array(memory.buffer, 0, size);
        assert.ok(output.every((value, i) => value === (name === "packet-append" ? i : size - 1 - i) % 251));
    }

    {
        const {run, memory} = entries.get("packet-double");
        const bytes = new Uint8Array(memory.buffer);
        assert.deepEqual(run(20), [0, limit]);
        assert.ok(bytes.every(value => value === 171));
        bytes.fill(0x5a);
        assert.deepEqual(run(21), [5, 0]);
        assert.ok(bytes.every(value => value === 0x5a));
        assert.deepEqual(run(8), [0, 256]);
        assert.ok(bytes.subarray(0, 256).every(value => value === 171));
        assert.equal(bytes[256], 0x5a);
    }

    {
        const {run, memory} = entries.get("packet-edits");
        const bytes = new Uint8Array(memory.buffer);
        const size = limit / 2;
        const original = Uint8Array.from({length: size}, (_, i) => i % 251);
        const changed = original.slice();
        for (let i = 0; i < 73; i++) {
            changed[i * 119 % size] += i;
        }
        bytes.set(original);
        const before = bytes.slice();
        assert.deepEqual(run(size + 1), [5, 0]);
        assert.deepEqual(bytes, before);
        assert.deepEqual(run(size), [0, limit]);
        assert.deepEqual(bytes.subarray(0, size), original);
        assert.deepEqual(bytes.subarray(size), changed);
    }
}

function checkOracle(module, folder) {
    assert.equal(WebAssembly.Module.imports(module).length, 0);
    const {memory, run, errorOffset} = new WebAssembly.Instance(module).exports;
    const compile = createStandaloneCompiler(module);
    assert.throws(() => compile(null), TypeError);
    assert.throws(() => compile("\udfff"), TypeError);
    assert.throws(() => compile("\ud800"), TypeError);
    assert.throws(() => compile("x".repeat(limit + 1)), RangeError);
    const read = name => readFileSync(join(folder, name));
    const sources = JSON.parse(read("sources.json"));
    const cases = JSON.parse(read("cases.json"));
    const programs = new Map();
    const view = new Uint8Array(memory.buffer);
    // A worker can bypass the JS adapter and call either entry directly.
    // Both must reject invalid lengths and malformed UTF-8 before running
    // the application or changing its source window.
    for (const entry of [run, errorOffset]) {
        view.fill(0x41);
        for (const tail of [[0x80], [0xed, 0xa0, 0x80], [0xf0, 0x9f, 0x8e]]) {
            view.set(tail, 16);
            const before = view.slice();
            assert.deepEqual(entry(16 + tail.length), [5, 0]);
            assert.deepEqual(view, before);
        }
        view.fill(0x41);
        const before = view.slice();
        for (const n of [-1, limit + 1, view.length + 1]) {
            assert.deepEqual(entry(n), [5, 0]);
            assert.deepEqual(view, before);
        }
    }
    let refusals = 0;
    for (const {source, file, offset} of sources) {
        const result = compile(source);
        assert.equal(result.offset, offset, source);
        const bytes = Buffer.from(result.bytes);
        assert.deepEqual(bytes, file ? read(file) : Buffer.alloc(0), source);
        const encoded = Buffer.from(source);
        view.set(encoded);
        assert.deepEqual(errorOffset(encoded.length), [0, offset], source);
        assert.ok(encoded.equals(view.subarray(0, encoded.length)), "Diagnostic changed the source");
        if (!file) { refusals++; continue; }
        assert.ok(WebAssembly.validate(bytes));
        const program = new WebAssembly.Module(bytes);
        assert.deepEqual(WebAssembly.Module.imports(program), []);
        assert.deepEqual(WebAssembly.Module.exports(program).map(e => e.name).sort(), ["main", "run"]);
        assert.ok(!programs.has(file), "Duplicate program image name " + file);
        programs.set(file, new WebAssembly.Instance(program).exports);
    }
    assert.ok(programs.size > 0 && refusals > 0);
    const {source, file} = sources.find(item => item.file);
    const saved = compile(source).bytes;
    assert.ok(compile("").offset >= 0);
    assert.deepEqual(Buffer.from(saved), read(file));
    saved.fill(0);
    assert.deepEqual(Buffer.from(compile(source).bytes), read(file));
    // Earlier evidence exercises statuses 0..3. Include every additional
    // Give failure class present in a newer compiler's reference cases.
    const highest = cases.reduce((n, test) => Math.max(n, test.Status), 3);
    assert.ok(Number.isInteger(highest) && highest <= 5);
    const statuses = Array(highest + 1).fill(0);
    for (const test of cases) {
        const {File, Status} = test;
        assert.ok(Number.isInteger(Status) && Status >= 0 && Status <= highest, File);
        const program = programs.get(File);
        assert.ok(program, "Missing compiled program " + File);
        checkProgram(program, test);
        statuses[Status]++;
    }
    assert.ok(statuses.every(n => n > 0));
    console.log("PASS", sources.length, "compiler results,", programs.size, "images,", refusals,
        "refusals,", cases.length, "calls. Status totals", statuses);
}

function checkProgram(program, {File, Arguments, Status, Expected}) {
    assert.deepEqual(program.run(...Arguments), [Status, Expected], File);
    if (Status === 0) assert.equal(program.main(...Arguments), Expected, File);
    else assert.throws(() => program.main(...Arguments), WebAssembly.RuntimeError, File);
}

// Run realistic editor sequences through the same instance. Use examples
// the supplied compiler accepts so this also exercises earlier packages
// with a smaller language surface.
function editSequences(module, model, directory) {
    const read = name => readFileSync(join(directory, name));
    const accepted = JSON.parse(read("sources.json")).filter(item => item.file);
    const calls = JSON.parse(read("cases.json"));
    const examples = new Map();
    for (const pattern of [/tail/i, /nested/i, /generic/i, /outcome/i, /array|column/i, /record/i, /loop/i, /text/i]) {
        const example = accepted.find(item => pattern.test(item.file) && /\breturn\b/.test(item.source));
        if (example) examples.set(example.file, example.source);
    }
    if (!examples.size) {
        const {file, source} = accepted.find(item => /\breturn\b/.test(item.source));
        examples.set(file, source);
    }
    const edits = [];
    for (const [file, source] of examples) {
        const prefix = "/* " + "\u00e9\u{1f3b8}".repeat(edits.length + 1) + " */\r\n";
        const text = prefix + source;
        edits.push({text, file}, {text: text.replace(/\breturn\b/, "return )")}, {text, file});
    }
    const input = JSON.stringify(edits.map(edit => edit.text));
    function reference(name) {
        const values = lines(invoke(["--browser-reference", model, name], input));
        assert.equal(values.length, edits.length);
        return values;
    }
    const results = reference("Browser.main");
    const offsets = reference("Playground.ErrorOffset");
    const compile = createStandaloneCompiler(module);
    let executions = 0;
    for (const [i, {text, file}] of edits.entries()) {
        const {bytes, offset} = compile(text);
        assert.equal(results[i].status, 0, text);
        assert.equal(offsets[i].status, 0, text);
        assert.equal(offset, offsets[i].value, text);
        assert.deepEqual(Buffer.from(bytes), Buffer.from(results[i].value, "base64"), text);
        if (!file) {
            assert.equal(bytes.length, 0, text);
            assert.ok(offset >= 0 && offset <= text.length, text);
            continue;
        }
        assert.equal(offset, -1, text);
        assert.deepEqual(Buffer.from(bytes), read(file), text);
        const program = new WebAssembly.Instance(validate(bytes)).exports;
        for (const test of calls.filter(test => test.File === file)) {
            checkProgram(program, test);
            executions++;
        }
    }
    assert.ok(executions > 0);
    console.log("PASS", edits.length, "Unicode edits with checked compiler images and offsets,", executions, "calls");
}

function stress(module, model) {
    const sources = [128, 256, 512, 1].map(n =>
        "namespace X; public int main(int x){return x" + "+1".repeat(n) + ";}");
    const expected = lines(invoke(["--browser-reference", model, "Browser.main"], JSON.stringify(sources)));
    const {run, memory} = new WebAssembly.Instance(module).exports;
    const view = new Uint8Array(memory.buffer);
    for (const [i, source] of sources.entries()) {
        const bytes = Buffer.from(source);
        view.set(bytes);
        const [status, size] = run(bytes.length);
        assert.equal(status, expected[i].status);
        if (status) {
            assert.equal(size, 0);
            assert.deepEqual(Buffer.from(view.subarray(0, bytes.length)), bytes);
        } else {
            assert.deepEqual(Buffer.from(view.subarray(0, size)), Buffer.from(expected[i].value, "base64"));
        }
    }
    console.log("PASS delayed field chains and reuse after failure", expected.map(x => x.status));
}

const [directory, ...options] = process.argv.slice(2);
if (!directory) unit();
else {
    const model = join(directory, "browser.json");
    const emit = ["--emit-standalone", model, "Browser.main", "Playground.ErrorOffset"];
    const bytes = invoke(emit);
    const module = validate(bytes);
    assert.ok(bytes.equals(invoke(emit)), "Emission from the same model must be deterministic");
    const path = options.find(x => x !== "--stress");
    if (path) assert.ok(bytes.equals(readFileSync(path)), "Source and reopened package must produce the same compiler");
    checkOracle(module, directory);
    for (const suffix of [["Missing.main"], ["Browser.main", "Browser.main"], ["Playground.ErrorOffset", "Browser.main"]]) {
        const rejected = spawnSync("dotnet", [checks, "--emit-standalone", model, ...suffix]);
        assert.notEqual(rejected.status, 0);
        assert.equal(rejected.stdout.length, 0);
        assert.match(rejected.stderr.toString(), /GV3010/);
    }
    if (options.includes("--stress")) {
        stress(module, model);
        editSequences(module, model, directory);
    }
}
