// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// After building, run node check.cjs PATH/TO/NumericWasmChecks.dll
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const cases = execFileSync("dotnet", [process.argv[2]], {encoding: "utf8", maxBuffer: 20 << 20});

// Validate storage independently of the return values. There must be just
// one copy of each distinct payload, initialized before the first call.
function storage(bytes, size) {
    let pos = 8;
    function leb() {
        let value = 0, shift = 0, byte;
        do {
            byte = bytes[pos++];
            value |= (byte & 127) << shift;
            shift += 7;
        } while (byte & 128);
        return value;
    }
    const sections = [];
    while (pos < bytes.length) {
        const id = bytes[pos++], length = leb(), end = pos + length;
        sections.push(id);
        if (id === 5) {
            const pages = Math.ceil(size / 65536);
            assert.deepEqual([leb(), leb(), leb(), leb()], [1, 1, pages, pages]);
            assert.equal(pos, end);
        }
        if (id === 11) {
            assert.deepEqual([...bytes.subarray(pos, pos + 5)], [1, 0, 0x41, 0, 0x0b]);
            pos += 5;
            assert.equal(leb(), size);
            assert.equal(end - pos, size);
        }
        pos = end;
    }
    assert.deepEqual(sections, size ? [1, 3, 5, 7, 10, 11] : [1, 3, 7, 10]);
}

const lines = cases.trim().split("\n");
assert.equal(lines.length, 10);
for (const line of lines) {
    const {wasm, length, tables} = JSON.parse(line);
    const bytes = Buffer.from(wasm, "base64");
    const mod = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(mod), []);
    assert.deepEqual(WebAssembly.Module.exports(mod), [{name: "run", kind: "function"}]);
    storage(bytes, tables * length);
    const {run} = new WebAssembly.Instance(mod).exports;
    assert.equal(run.length, 1);
    bytes.fill(0);
    const second = new WebAssembly.Instance(mod).exports.run;
    for (const i of [-2147483649, -1, 0, 1, 127, 128, 255, 256, 65535, 65536, length - 1, length, 2147483648]) {
        const value = 255 - ((i ^ (i >> 8) ^ (i >> 16)) & 255);
        // Eight loop bodies contribute 1 through 8 twice. The two-table
        // case reads the patterned table twice and the 128 table once.
        const result = tables === 8 ? 72 : tables === 2 ? 2 * value + 128 : value;
        const expected = i < 0 || i >= length ? [5, 0n] : [0, BigInt(result)];
        for (const read of [run, second, run]) assert.deepEqual(read(BigInt(i)), expected);
    }
}
console.log("PASS numeric Wasm identity pins, private tables, page boundaries, deduplication and repeated reads");
