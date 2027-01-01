// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Run from the checkout root after building NumericWasmChecks in Release.
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const path = require("node:path");

const checks = path.join(__dirname, "bin/Release/net10.0/NumericWasmChecks.dll");
function models(mode) {
    const lines = execFileSync("dotnet", [checks, mode], {encoding: "utf8", maxBuffer: 32 << 20});
    return lines.trim().split("\n").map(line => JSON.parse(line));
}

function instantiate({name, wasm}, buffer) {
    const image = Buffer.from(wasm, "base64");
    const mod = new WebAssembly.Module(image);
    assert.ok(WebAssembly.validate(image), name);
    assert.deepEqual(WebAssembly.Module.imports(mod), [], name);
    const exports = [{name: "run", kind: "function"}];
    if (buffer) exports.push({name: "memory", kind: "memory"});
    assert.deepEqual(WebAssembly.Module.exports(mod), exports, name);
    return new WebAssembly.Instance(mod).exports;
}

function records() {
    const cases = models("--records");
    let calls = 0;
    for (const item of cases) {
        const {name, vectors} = item;
        const {run, memory} = instantiate(item, vectors[0].bytes !== null);
        const zeros = vectors[0].result.map(() => 0n);
        assert.equal(run.length, memory ? 2 : vectors[0].input.length, name);
        if (memory) {
            assert.equal(memory.buffer.byteLength, 65536);
            for (const [start, size] of [[-1n, 0n], [0n, -1n], [65536n, 1n], [65537n, 0n],
                                         [1n << 32n, 1n], [2n, 1n << 32n], [1n << 62n, 1n << 62n]])
                assert.deepEqual(run(start, size), [5, ...zeros], name);
            if (name === "skipped") assert.deepEqual(run(65536n, 0n), [0, 0n, 9n]);
            if (name === "lookup") {
                new Uint8Array(memory.buffer)[65535] = 1;
                assert.deepEqual(run(65535n, 1n), [0, 1n, 121n, 90n]);
            }
            if (name === "mixed") {
                assert.deepEqual(run(65536n, 0n), [0, 65537n, 211n]);
                assert.deepEqual(new Uint8Array(memory.buffer), new Uint8Array(65536));
            }
            memory.grow(name === "large" ? 31 : 1);
            assert.throws(() => memory.grow(32), RangeError);
        }
        if (name === "nested") {
            const valid = vectors[0].input.map(BigInt);
            for (const [index, value] of [[0, 2n], [1, -32769n], [2, 1n << 32n]]) {
                const bad = [...valid];
                bad[index] = value;
                assert.deepEqual(run(...bad), [5, ...zeros], name);
            }
        }
        for (const {input, bytes, status, result} of [...vectors, vectors[0]]) {
            const expected = [status, ...result.map(BigInt)];
            if (memory) {
                const data = Buffer.from(bytes, "base64");
                const view = new Uint8Array(memory.buffer);
                for (const offset of [65535, view.length - data.length]) {
                    view.fill(0xa5);
                    view.set(data, offset);
                    const before = view.slice();
                    assert.deepEqual(run(BigInt(offset), BigInt(data.length)), expected, name);
                    assert.deepEqual(view, before, name);
                    calls++;
                }
            } else {
                assert.deepEqual(run(...input.map(BigInt)), expected, name);
                calls++;
            }
        }
        if (name === "mixed") {
            const view = new Uint8Array(memory.buffer);
            view.fill(0x5a);
            assert.deepEqual(run(65536n, 1n), [0, 1n, 90n]);
            assert.deepEqual(run(65536n, 2n), [3, 0n, 0n]);
            assert.deepEqual(run(65536n, 0n), [0, 65537n, 211n]);
        }
        if (name === "lookup") {
            const view = new Uint8Array(memory.buffer);
            for (const [index, expected] of [
                [1, [0, 1n, 121n, 90n]],
                [2, [5, ...zeros]],
                [3, [5, ...zeros]],
                [0, [0, 1n, 120n, 65n]]
            ]) {
                view[0] = index;
                assert.deepEqual(run(0n, 1n), expected);
            }
        }
        if (name === "guard") {
            assert.deepEqual(run(7n), [0, 8n, 6n]);
            assert.deepEqual(run(0n), [2, 0n, 0n]);
            assert.deepEqual(run(-1n), [4, 0n, 0n]);
            assert.deepEqual(run(2147483647n), [1, 0n, 0n]);
            assert.deepEqual(run(2147483648n), [5, 0n, 0n]);
        }
        if (name === "u64" || name === "different-terminal") {
            const canonical = name === "u64";
            const fault = [4, 0n, 0n];
            for (const [bytes, expected] of [
                [[128, 1], canonical ? [0, 128n, 2n] : fault],
                [[128, 0], canonical ? fault : [0, 0n, 2n]],
                [[1], [0, 1n, 1n]], [[128], fault], [[255, 127], [0, 16383n, 2n]]
            ]) {
                new Uint8Array(memory.buffer).set(bytes, 3);
                assert.deepEqual(run(3n, BigInt(bytes.length)), expected, name);
            }
        }
        if (name === "header" || name === "repeated-start") {
            const sequential = name === "header";
            const fault = [4, ...zeros];
            for (const [bytes, expected] of [
                [[42], fault], [[42, 128, 0], fault],
                [[42, 3], sequential ? fault : [0, 42n, 3n, 3n, 2n]],
                [[42, 3, 7], sequential ? [0, 42n, 3n, 7n, 3n] : [0, 42n, 3n, 3n, 2n]],
                [[42, 128, 1], sequential ? fault : [0, 42n, 128n, 128n, 3n]]
            ]) {
                new Uint8Array(memory.buffer).set(bytes, 3);
                assert.deepEqual(run(3n, BigInt(bytes.length)), expected, name);
            }
        }
        if (name === "header") {
            new Uint8Array(memory.buffer).set([7, 128, 1, 255, 1, 22], 3);
            assert.deepEqual(run(3n, 0n), [3, ...zeros]);
            assert.deepEqual(run(3n, 4n), [4, ...zeros]);
            assert.deepEqual(run(3n, 6n), [0, 7n, 128n, 255n, 5n]);
        }
    }
    console.log(`PASS ${cases.length} record modules and ${calls} checked/CIL/Wasm calls, including borrowed windows`);
}

function writers() {
    const cases = models("--writers");
    let count = 0;
    for (const item of cases) {
        const {name, source, vectors} = item;
        const {run, memory} = instantiate(item, true);
        assert.equal(run.length, vectors[0].input.length + (source === null ? 2 : 3), name);
        const normal = vectors[0].input.map(BigInt);
        if (source !== null) normal.splice(source, 0, 0n);
        const first = new Uint8Array(memory.buffer);
        first.fill(0x6c);
        const initial = first.slice();
        for (const [start, size] of [[-1n, 1n], [0n, -1n], [65535n, 2n], [65537n, 0n],
                                     [1n << 32n, 1n], [0n, 1n << 32n], [1n << 62n, 1n << 62n]]) {
            assert.deepEqual(run(...normal, start, size), [5, 0n], name);
            if (source !== null) {
                const bad = [...normal];
                bad.splice(source, 2, start, size);
                assert.deepEqual(run(...bad, 0n, 1n), [5, 0n], name);
            }
            assert.deepEqual(first, initial, name);
        }
        memory.grow(name === "repeat" ? 31 : 1);
        const view = new Uint8Array(memory.buffer);
        for (const {input, bytes, expected, calls} of vectors) {
            const data = bytes === null ? null : Buffer.from(bytes, "base64");
            const output = expected === null ? null : Buffer.from(expected, "base64");
            for (const {from, to, room, status, written} of calls) {
                const args = input.map(BigInt);
                view.fill(0xa5);
                if (data) {
                    args.splice(source, 0, BigInt(from));
                    view.set(data, from);
                }
                const want = view.slice();
                if (!status) want.set(output, to);
                const where = `${name} from=${from} to=${to} capacity=${room}`;
                assert.deepEqual(run(...args, BigInt(to), BigInt(room)), [status, BigInt(written)], where);
                assert.deepEqual(view, want, where);
                count++;
            }
        }
        if (name === "ordered") {
            assert.deepEqual(run(0n, 0n, 0n), [2, 0n]);
            assert.deepEqual(run(-1n, BigInt(view.length), 0n), [0, 0n]);
            assert.deepEqual(run(256n, 0n, 0n), [1, 0n]);
            assert.deepEqual(run(2n, 0n, 1n), [6, 0n]);
            assert.deepEqual(run(2n, 0n, 2n), [0, 2n]);
            assert.deepEqual([...view.subarray(0, 2)], [2, 50]);
        }
    }
    console.log(`PASS ${cases.length} writer modules and ${count} checked/CIL/Wasm calls, including capacity and overlap`);
}

function arrays() {
    const cases = models("--arrays");
    let checked = 0, limits = 0;
    for (const item of cases) {
        const {name, vectors} = item;
        const {run, memory} = instantiate(item, true);
        const arity = vectors[0].buffers.length;
        assert.equal(run.length, arity * 2, name);
        for (let i = 0; i < arity; i++) {
            const bad = Array(arity * 2).fill(0n);
            for (const [start, length] of [[-1n, 1n], [0n, -1n], [65535n, 2n], [1n << 32n, 1n]]) {
                bad.splice(2 * i, 2, start, length);
                assert.deepEqual(run(...bad), [5, 0n], name);
            }
        }
        for (const vector of vectors) {
            const {buffers, length, fill, status, value} = vector;
            if (!buffers) {
                if (memory.buffer.byteLength === 65536) memory.grow(31);
                limits++;
            } else checked++;
            const data = buffers ? buffers.map(b => Buffer.from(b, "base64")) : [Buffer.alloc(length, fill)];
            const view = new Uint8Array(memory.buffer);
            view.fill(0x7f);
            let offset = view.length;
            const args = [];
            for (const buffer of data) {
                offset -= buffer.length;
                view.set(buffer, offset);
                args.push(BigInt(offset), BigInt(buffer.length));
                offset -= 3;
            }
            const before = view.slice();
            const actual = run(...args);
            assert.deepEqual(actual, [status, BigInt(value)], name);
            assert.deepEqual(view, before, name);
            if (name === "tickets" && data[0].length === 2) assert.deepEqual(actual, [0, 125n]);
            if (name === "divide" && length) assert.deepEqual(actual, [5, 0n]);
            if (name === "mixed" && data[0].length === 8) assert.deepEqual(actual, [0, 0n]);
        }
    }
    console.log(`PASS ${cases.length} array modules, ${checked} checked/CIL/Wasm calls and ${limits} CIL/Wasm limits`);
}

function transforms() {
    const cases = models("--transforms");
    let checked = 0, calls = 0, limits = 0;
    for (const item of cases) {
        const {name, vectors} = item;
        const {run, memory} = instantiate(item, true);
        assert.equal(run.length, 4, name);
        const first = new Uint8Array(memory.buffer);
        first.fill(0x73);
        const untouched = first.slice();
        for (const [start, size] of [[-1n, 1n], [0n, -1n], [65535n, 2n], [65537n, 0n],
                                     [1n << 32n, 0n], [0n, 1n << 32n], [1n << 62n, 1n << 62n]]) {
            assert.deepEqual(run(start, size, 0n, 0n), [5, 0n], name);
            assert.deepEqual(run(0n, 0n, start, size), [5, 0n], name);
            assert.deepEqual(first, untouched, name);
        }
        memory.grow(1);
        const view = new Uint8Array(memory.buffer);
        const from = 65535;
        for (const {input, expected, status} of vectors) {
            checked++;
            const data = Buffer.from(input, "base64");
            const output = expected === null ? null : Buffer.from(expected, "base64");
            const size = output?.length ?? data.length;
            if (name === "faults" && data.length === 2) assert.equal(status, data[0] === 0 ? 2 : 1);
            if (name === "intermediate" && data.length === 3 && data[0] === 255) assert.equal(status, 1);
            if (name === "orders" && data.length === 8)
                assert.deepEqual([0, 4, 8, 12].map(i => output.readInt32LE(3 * 16 + i)), [2, 6, 34, 20]);
            if (name === "telemetry" && data.length === 6) assert.deepEqual([...output.subarray(72)], [255, 4]);
            // Capacity can include the source if the written prefix is disjoint.
            for (const [to, room] of [[3, size], [from, Math.max(0, size - 1)], [from, size],
                                      [from - size, size + 2], [view.length - size, size]]) {
                view.fill(0xa5);
                view.set(data, from);
                const want = view.slice();
                const code = status || (room < size ? 6 : to === from && data.length && size ? 7 : 0);
                if (!code) want.set(output, to);
                const where = `${name} length=${data.length} to=${to} capacity=${room}`;
                assert.deepEqual(run(BigInt(from), BigInt(data.length), BigInt(to), BigInt(room)),
                    [code, BigInt(code ? 0 : size)], where);
                assert.deepEqual(view, want, where);
                calls++;
            }
        }
        memory.grow(30);
        const full = new Uint8Array(memory.buffer);
        const before = full.slice();
        assert.deepEqual(run(0n, 1048577n, 0n, 0n), [5, 0n], name);
        assert.deepEqual(full, before, name);
        if (item.limit !== null) {
            full.fill(255, 0, 1048576);
            full.fill(0x5a, 1048576);
            assert.deepEqual(run(0n, 1048576n, 1048576n, 1048576n), [0, 1048576n], name);
            assert.ok(full.subarray(0, 1048576).every(b => b === 255), name);
            assert.ok(full.subarray(1048576).every(b => b === item.limit), name);
            limits++;
        }
    }
    console.log(`PASS ${cases.length} transform modules, ${checked} checked/CIL cases, ${calls} Wasm calls and ${limits} CIL/Wasm limits`);
}

function collections(mode) {
    const cases = models("--" + mode);
    let compared = 0, reference = 0, calls = 0;
    for (const item of cases) {
        const {name, vectors, supportsCil} = item;
        const {run, memory} = instantiate(item, true);
        assert.equal(run.length, 4, name);
        memory.grow(1);
        const view = new Uint8Array(memory.buffer);
        view.fill(0x7c);
        const before = view.slice();
        for (const [start, size] of [[-1n, 1n], [0n, -1n], [131071n, 2n], [1n << 32n, 0n], [0n, 1n << 32n]]) {
            assert.deepEqual(run(start, size, 3n, 0n), [5, 0n], name);
            assert.deepEqual(run(7n, 0n, start, size), [5, 0n], name);
        }
        if (mode === "maps") {
            for (const size of [1n, 2n, 3n, 5n]) assert.deepEqual(run(0n, size, 8n, 8n), [5, 0n], name);
        }
        assert.deepEqual(view, before, name);
        for (const {input, expected, status} of vectors) {
            const data = Buffer.from(input, "base64");
            const output = expected === null ? null : Buffer.from(expected, "base64");
            const from = 65535, size = output?.length ?? 4;
            if (supportsCil) compared++; else reference++;
            for (const [to, room] of [[7, size], [from, size], [7, Math.max(0, size - 1)],
                                      [from - size, size + 4]]) {
                view.fill(0xa5);
                view.set(data, from);
                const want = view.slice();
                const code = status || (room < size ? 6 : to === from && data.length && size ? 7 : 0);
                if (!code) want.set(output, to);
                const where = `${name} length=${data.length} to=${to} capacity=${room}`;
                assert.deepEqual(run(BigInt(from), BigInt(data.length), BigInt(to), BigInt(room)),
                    [code, BigInt(code ? 0 : size)], where);
                assert.deepEqual(view, want, where);
                calls++;
            }
        }
        if (name === "required" || name === "unused") {
            view.fill(0);
            assert.deepEqual(run(0n, 4n, 5n, 4n), name === "required" ? [2, 0n] : [0, 4n]);
        }
        if (name === "skip") {
            view.set([0, 0, 1, 0, 2, 3, 4, 5]);
            assert.deepEqual(run(0n, 8n, 11n, 32n), [0, 32n]);
            const result = new DataView(memory.buffer, 11, 32);
            assert.deepEqual([0, 8, 16, 24].map(i => result.getBigInt64(i, true)), [1n, -9n, 2n, -5n]);
        }
        if (name === "fixed" || name === "Add") {
            // Fill both memories to their exact limits, then reuse the same
            // instance. Check the last row as well as the first page.
            const bytes = 1 << 20, output = name === "fixed" ? 8 * bytes : bytes;
            memory.grow((bytes + output) / 65536 - 2);
            assert.throws(() => memory.grow(1), RangeError);
            const full = new Uint8Array(memory.buffer);
            full.fill(0, 0, bytes);
            full.fill(0xa5, bytes);
            assert.deepEqual(run(0n, BigInt(bytes + 4), 0n, 0n), [5, 0n]);
            assert.deepEqual(run(0n, BigInt(bytes), BigInt(bytes), BigInt(output)), [0, BigInt(output)]);
            const result = new DataView(memory.buffer, bytes, output);
            if (name === "fixed") {
                for (const i of [0, 4095, 4096, output / 16 - 1]) {
                    assert.equal(result.getBigInt64(i * 16, true), BigInt(i));
                    assert.equal(result.getBigInt64(i * 16 + 8, true), 0n);
                }
            } else {
                for (const i of [0, 65532, 65536, output - 4]) assert.equal(result.getInt32(i, true), 0x51234abc);
            }
            assert.deepEqual(run(0n, 0n, 0n, 0n), [0, 0n]);
        }
    }
    console.log(`PASS ${cases.length} ${mode.slice(0, -1)} modules, ${compared} reference/CIL cases, ${reference} reference-only cases and ${calls} Wasm calls`);
}

const suites = {records, writers, arrays, transforms, maps: () => collections("maps"), segments: () => collections("segments")};
if (process.argv.length === 2) Object.values(suites).forEach(test => test());
else for (const name of process.argv.slice(2)) suites[name]();
