// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// All ABI fixtures are engine-valid modules, independent of the Give emitter.
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
const {File} = require("node:buffer");
require("./assets/numeric.js");

const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const imageName = "GiveNumeric.wasm";
const i32 = 127, i64 = 126;
function leb(n) {
    const bytes = [];
    while (n >= 128) { bytes.push(128 | (n & 127)); n >>>= 7; }
    return [...bytes, n];
}
function image({args = [i64], results = [i32, i64], body = [65, 0, 32, 0],
    memory, segments, expose, start, state, imported, extra, label = "run"} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    function section(id, payload) { bytes.push(id, ...leb(payload.length), ...payload); }
    const name = text => [text.length, ...Buffer.from(text)];
    const types = [[96, args.length, ...args, results.length, ...results]];
    const bodies = [body];
    if (start) { types.push([96, 0, 0]); bodies.push([0]); } // Traps if run at startup.
    if (extra) bodies.push(body);
    section(1, [types.length, ...types.flat()]);
    if (imported) section(2, [1, ...name("env"), ...name("read"), 0, 0]);
    section(3, [bodies.length, ...bodies.map((_, i) => start ? i : 0)]);
    if (memory) section(5, [1, ...memory]);
    if (state) section(6, [1, i32, 1, 65, 0, 11]);
    const exports = [[...name(label), 0, imported ? 1 : 0]];
    if (expose) exports.push([...name("memory"), 2, 0]);
    section(7, [exports.length, ...exports.flat()]);
    if (start) section(8, [1]);
    section(10, [bodies.length, ...bodies.flatMap(code => [...leb(code.length + 2), 0, ...code, 11])]);
    if (segments) section(11, [segments.length, ...segments.flat()]);
    const data = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(data), "Invalid numeric test image");
    return data;
}

function manifest(bytes) {
    return {schema: "give.compilation.v1", target: "wasm", program: "numeric", file: imageName,
        input: "int", output: "int", planSha256: "0".repeat(64), imageSha256: hash(bytes), cilSha256: null};
}

async function contracts() {
    const bytes = image(), api = manifest(bytes);
    const file = new File([bytes], imageName);
    const metadata = data => new File([data], "api.json");
    const load = (data, wasm = file) => GiveNumeric.files([wasm, metadata(data)]);
    const check = (api, wasm) => load(JSON.stringify(api), wasm);
    const paired = {schema: "give.numeric.v1", input: "int", output: "int", leaves: ["int"],
        assembly: "GiveNumeric", type: "Give.Generated.Numeric", method: "Run", wasmExport: "run",
        planSha256: api.planSha256, wasmSha256: hash(bytes), assemblySha256: "1".repeat(64)};
    for (const doc of [api, paired, {...paired, schema: "give.numeric.v2"}]) {
        const item = await check(doc);
        assert.equal(item.digest, hash(bytes));
        assert.deepEqual(item.bytes, bytes);
    }
    for (const [changes, error] of [
        [{wasmExport: "run"}, /Conflicting/], [{schema: "other"}, /schema/], [{target: "cil"}, /target wasm/],
        [{target: "aot"}, /target wasm/], [{program: "console"}, /Console/],
        [{file: "GiveConsole.wasm"}, /GiveNumeric/], [{cilSha256: api.planSha256}, /target wasm/],
        [{input: "bool"}, /int main/], [{output: "long"}, /int main/],
        [{planSha256: null}, /SHA-256/], [{imageSha256: "g".repeat(64)}, /SHA-256/]
    ]) await assert.rejects(check({...api, ...changes}), error);
    for (const changes of [{leaves: []}, {leaves: ["int", "int"]}, {leaves: ["long"]},
        {wasmExport: "start"}, {assemblySha256: null}, {method: "Other"}])
        await assert.rejects(check({...paired, ...changes}), /input|manifest/);
    await assert.rejects(check({...paired, target: "cil"}), /Conflicting/);
    await assert.rejects(load('{"t\\u0061rget":"cil",' + JSON.stringify(api).slice(1)), /Duplicate/);
    for (const bad of ["null", "[]", "{", Uint8Array.of(255)])
        await assert.rejects(load(bad), /api\.json/);
    for (const invalid of [null, [], [file], [file, null], [file, file], [file, metadata("{}"), file]])
        await assert.rejects(GiveNumeric.files(invalid), /together/);
    await assert.rejects(load(" ".repeat(32769)), /32 KiB/);
    for (const size of [0, 8 * 1024 * 1024 + 1])
        await assert.rejects(check(api, {name: imageName, size}), /8 MiB/);
    await assert.rejects(check(api, {name: imageName, size: 9, arrayBuffer: async () => bytes.buffer}), /read/);
    await assert.rejects(GiveNumeric.bind(bytes, "1".repeat(64)), /digest/);
    const wrongVersion = bytes.slice();
    wrongVersion[4] = 2;
    await assert.rejects(GiveNumeric.bind(wrongVersion, hash(wrongVersion)), /version 1/);
    const header = bytes.slice(0, 4);
    await assert.rejects(GiveNumeric.bind(header, hash(header)), /header/);
    const truncated = bytes.slice(0, -1);
    await assert.rejects(GiveNumeric.bind(truncated, hash(truncated)), /compile/);
    for (const text of ["", " ", "1.0", "0x1", "1e2", "−1", "2147483648", "-2147483649", "0".repeat(33)])
        assert.throws(() => GiveNumeric.integer(text), /integer/);
    assert.equal(GiveNumeric.integer(" +0013 "), 13n);

    const copy = Buffer.concat([Buffer.of(1), bytes, Buffer.of(2)]);
    const binding = GiveNumeric.bind(copy.subarray(1, -1), hash(bytes));
    copy.fill(0);
    const run = await binding;
    for (const n of [-2147483648n, 2147483647n, 0n]) assert.deepEqual(run(n), [0, n]);
    for (const args of [[], [1n, 2n], [1], ["1"], [null], [2147483648n], [-2147483649n], [1n << 64n]])
        assert.throws(() => run(...args), /signed 32-bit/);

    const fixed = [1, 1, 1], segment = [0, 65, 0, 11, 1, 42];
    const table = {memory: fixed, segments: [segment]};
    const bind = async options => {
        const data = image(options);
        return GiveNumeric.bind(data, hash(data));
    };
    for (const [options, error] of [
        [{args: [], body: [65, 0, 66, 42]}, /signature/],
        [{args: [i64, i64]}, /signature/],
        [{args: [i32], body: [65, 0, 66, 42]}, /signature/],
        [{results: [i64], body: [32, 0]}, /signature/],
        [{results: [i64, i32], body: [32, 0, 65, 0]}, /signature/],
        [{imported: true}, /no imports/], [{extra: true}, /one defined/],
        [{label: "other"}, /only Wasm export/], [{state: true}, /section 6/],
        [{start: true}, /start function/], [{...table, expose: true}, /private/],
        [{memory: fixed}, /initialized/], [{segments: [[1, 1, 42]]}, /initialized/],
        [{...table, memory: [0, 1]}, /fixed/], [{...table, memory: [3, 1, 1]}, /unshared/],
        [{...table, memory: [1, 1, 2]}, /fixed/], [{...table, memory: [1, 0, 0]}, /fixed/],
        [{...table, memory: [1, ...leb(129), ...leb(129)]}, /128 pages/],
        [{...table, memory: [1, 2, 2]}, /length/],
        [{memory: fixed, segments: [[0, 65, 1, 11, 1, 42]]}, /offset zero/],
        [{memory: fixed, segments: [[1, 1, 42]]}, /active/],
        [{memory: fixed, segments: [segment, segment]}, /one active/]
    ]) await assert.rejects(bind(options), error);

    const read = await bind({...table, body: [65, 0, 65, 0, 0x31, 0, 0]});
    assert.deepEqual(read(0n), [0, 42n]);
    const trap = await bind({body: [0]});
    assert.throws(() => trap(0n), /trapped/);
    for (const [status, value] of [[-1, 0], [6, 0], [3, 1]]) {
        const bad = await bind({body: [65, status & 127, 66, value]});
        assert.throws(() => bad(1n), /Invalid Wasm result/);
    }
    for (const bad of [null, [0], [0, 1], [0, 2147483648n], [0, -2147483649n], [0.5, 0n], [2, 1n]])
        assert.throws(() => GiveNumeric.result(bad), /Invalid Wasm result/);
    console.log("PASS numeric browser manifests, digests, ABI, memory, inputs, traps and results");
}

module.exports = {image, manifest};
if (require.main === module) contracts().catch(error => { console.error(error); process.exitCode = 1; });
