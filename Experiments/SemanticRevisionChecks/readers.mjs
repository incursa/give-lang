// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";

const [flag, filter, program, root, library] = process.argv.slice(2);
if (process.argv.length !== 7 || flag !== "--filter" || filter !== "readers")
    throw new Error("Expected --filter readers <SemanticRevisionChecks.dll> <repository> <Monad.Library.dll>.");

const lines = execFileSync("dotnet", [program, "--emit-readers", "--source", root, "--library", library],
    {encoding: "utf8"}).trim().split(/\r?\n/);
const rows = lines.map(line => JSON.parse(line));
const ordinary = ["u32", "u64", "header"];
const mutations = ["different-terminal", "repeated-start"];
const unsupported = ["scalar", "variable-leaf"];
assert.deepEqual(rows.map(row => row.name), [...ordinary, ...mutations, ...unsupported]);

// Use mathematical integers and a base-128 place value. A missing word,
// nonminimal last group or out-of-range value violates the Give contract.
function decode(data, start, width, forbidden = 0) {
    let value = 0n, place = 1n;
    for (let index = start; index < data.length; index++) {
        const byte = data[index];
        value += BigInt(byte % 128) * place;
        if (value >= 2n ** BigInt(width)) return null;
        if (byte < 128) {
            if (index > start && byte === forbidden) return null;
            return [BigInt.asIntN(64, value), BigInt(index + 1)];
        }
        place *= 128n;
        if (place >= 2n ** BigInt(width)) return null;
    }
    return null;
}

function expected(name, data) {
    if (name === "header" || name === "repeated-start") {
        if (data.length === 0) return [3, 0n, 0n, 0n, 0n];
        const a = decode(data, 1, 32);
        const z = a && decode(data, name === "header" ? Number(a[1]) : 1, 64);
        return z ? [0, BigInt(data[0]), a[0], ...z] : [4, 0n, 0n, 0n, 0n];
    }
    const word = decode(data, 0, name === "u32" ? 32 : 64, name === "different-terminal" ? 1 : 0);
    return word ? [0, ...word] : [4, 0n, 0n];
}

function* samples(header) {
    yield [];
    if (header) yield [7];
    for (const bytes of [[0], [255], [128, 0], [128, 1], [7, 1, 0], [7, 128, 1, 255, 1, 22]])
        yield bytes;
    // A continuation at the last byte must not read a sentinel past the window.
    for (let position = 0; position < 10; position++) {
        const high = Array(position).fill(255);
        const low = Array(position).fill(128);
        for (let last = 0; last < 256; last++) {
            if (header) {
                yield [37, ...high, last, 3];
                yield [37, 128, 1, ...low, last];
            } else {
                yield [...high, last, 3];
                yield [...low, last];
            }
        }
    }
}

function checkModule({name, bytes}) {
    const binary = Buffer.from(bytes, "base64");
    assert.ok(WebAssembly.validate(binary), name);
    const module = new WebAssembly.Module(binary);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    const {memory, run} = new WebAssembly.Instance(module).exports;
    assert.equal(run.length, 2);
    const buffer = new Uint8Array(memory.buffer);
    const header = name === "header" || name === "repeated-start";
    const fault = [5, ...Array(header ? 4 : 2).fill(0n)];
    let calls = 0, successes = 0;
    for (const data of samples(header)) {
        const want = expected(name, data);
        for (const start of [13, buffer.length - data.length]) {
            const end = start + data.length;
            buffer.fill(0x55, start - 1, end + 1);
            buffer.set(data, start);
            const before = buffer.slice(start - 1, end + 1);
            const label = name + " at " + start + " [" + data + "]";
            assert.deepEqual(run(BigInt(start), BigInt(data.length)), want, label);
            assert.deepEqual(buffer.subarray(start - 1, end + 1), before, label + " wrote to the source");
            if (want[0] === 0) successes++;
            calls++;
        }
    }
    const size = BigInt(buffer.length);
    const before = buffer.slice();
    for (const args of [[-1n, 0n], [0n, -1n], [size + 1n, 0n], [size, 1n], [1n, size], [-2n, 4n]]) {
        assert.deepEqual(run(...args), fault, name + " invalid window " + args);
        calls++;
    }
    assert.deepEqual(buffer, before, name + " wrote memory for a refused window");
    console.log("Verified", name, calls, "calls,", successes, "successes,", calls - successes, "faults");
    return calls;
}

// Keep the pre-emission gate separate. Correct execution cannot discharge
// an expected GV3010, and the first discrepancy must not hide the second.
let passed = 0, failed = 0, calls = 0;
for (const row of rows) {
    const {name, bytes, refusal} = row;
    const requireRefusal = !ordinary.includes(name);
    if (requireRefusal && !bytes && /^GV3010: .+/.test(refusal)) {
        console.log("Verified", name, refusal);
        passed++;
        continue;
    }
    if (requireRefusal) {
        console.error("Failing", name, "expected GV3010 before emission");
        failed++;
    }
    if (unsupported.includes(name)) continue;
    try {
        calls += checkModule(row);
        passed++;
    } catch (error) {
        console.error("Failing", name, error);
        failed++;
    }
}
console.log("Verified", passed, "failing", failed, "checked calls", calls);
if (failed) process.exitCode = 1;
