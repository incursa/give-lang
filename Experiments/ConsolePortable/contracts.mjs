// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Hand-built, engine-valid modules isolate the Console ABI from the compiler.
import assert from "node:assert/strict";
import {bind} from "./GiveConsole.mjs";

const i32 = 0x7f, text = 0x6f;
const name = s => [s.length, ...Buffer.from(s)];
function leb(n) {
    const result = [];
    while (n >= 128) { result.push(128 | n & 127); n >>>= 7; }
    return [...result, n];
}
function constant(n) {
    const bytes = [0x41];
    while (n < -64 || n > 63) { bytes.push(128 | n & 127); n >>= 7; }
    return [...bytes, n & 127];
}
const type = (args, results) => [0x60, args.length, ...args, results.length, ...results];
const main = type([], [i32, i32]);
const read = type([], [i32, i32]);
const literal = type([i32, i32], [i32, text]);
const write = type([text], [i32, i32]);
const success = [0x41, 0, 0x41, 0];

function image({imports = [], run = main, code = success, start, memory, data,
    hidden = false, segments, extra = false} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    function section(id, payload) { bytes.push(id, ...leb(payload.length), ...payload); }
    const types = [...imports.map(i => i[1]), run];
    const bodies = [code];
    if (start) { types.push(type([], [])); bodies.push(start); }
    section(1, [types.length, ...types.flat()]);
    if (imports.length) section(2, [imports.length, ...imports.flatMap(([key, , owner = "give"], i) =>
        [...name(owner), ...name(key), 0, i])]);
    section(3, [bodies.length, ...bodies.map((_, i) => imports.length + i)]);
    if (memory) section(5, [1, ...memory]);
    const exports = [[...name("run"), 0, imports.length]];
    if (memory && !hidden) exports.push([...name("memory"), 2, 0]);
    if (extra) exports.push([...name("other"), 0, imports.length]);
    section(7, [exports.length, ...exports.flat()]);
    if (start) section(8, [imports.length + 1]);
    section(10, [bodies.length, ...bodies.flatMap(body => [...leb(body.length + 2), 0, ...body, 11])]);
    if (segments) section(11, [segments.length, ...segments.flat()]);
    else if (data) section(11, [1, 0, ...constant(0), 11, ...leb(data.length), ...data]);
    const result = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(result), "Invalid test fixture");
    return result;
}

let reads = 0, output = "";
const input = () => { reads++; return 42; };
const send = s => { output += s; };
function refuse(options, reason, bytesOnly = false) {
    const bytes = image(options);
    for (const artifact of bytesOnly ? [bytes] : [new WebAssembly.Module(bytes), bytes]) {
        assert.throws(() => bind(artifact, input, send), reason);
        assert.equal(reads, 0);
        assert.equal(output, "");
    }
}

refuse({run: type([], [i32]), code: constant(0)}, /run.*signature/i);
refuse({run: type([0x7d], [i32, i32])}, /run.*signature/i);
refuse({run: type([i32, i32], [i32, i32])}, /run.*signature/i);
refuse({extra: true}, /export.*other/i);
refuse({imports: [["Read", read, "other"]]}, /other\.Read/);
refuse({imports: [["constructor", read]]}, /give\.constructor/);
refuse({imports: [["Read", read], ["Read", read]]}, /duplicate.*Read/i);
refuse({imports: [["Read", type([], [i32, text])]]}, /Read.*signature/i);
refuse({imports: [["Write", type([i32], [i32, i32])]]}, /Write.*signature/i);
refuse({imports: [["WriteStyled", write]]}, /WriteStyled.*signature/i);
refuse({imports: [["Read", read]], run: type([i32], [i32, i32])}, /argument.*input/i);
refuse({imports: [["Read", read]], start: [0x10, 0, 0x1a, 0x1a]}, /start|initialization/i);
refuse({imports: [["literal", literal]]}, /memory/i);
refuse({memory: [1, 1, 1]}, /memory/i);

const base = {imports: [["literal", literal], ["Write", write]], memory: [1, 1, 1]};
refuse({...base, memory: [0, 1]}, /fixed/i);
refuse({...base, memory: [1, 1, 2]}, /fixed/i);
refuse({...base, memory: [3, 1, 1]}, /fixed/i); // shared
refuse({...base, memory: [1, 0, 0]}, /memory/i);
refuse({...base, memory: [1, ...leb(129), ...leb(129)]}, /memory/i);
refuse({...base, memory: [1, 2, 2], data: [65]}, /memory/i, true);
refuse({...base, hidden: true}, /memory/i);
refuse({memory: base.memory, hidden: true}, /memory/i, true);
const active = offset => [0, ...constant(offset), 11, 1, 65];
for (const segments of [[active(1)], [active(65536)], [active(0), active(0)], [[1, 1, 65]]])
    refuse({...base, segments}, /literal segment/i, true);

function message(at, count, data = [65], memory = base.memory) {
    return image({...base, memory, data, code: [...constant(at), ...constant(count),
        0x10, 0, 0x10, 1, 0x1a, 0x1a, 0x1a, ...success]});
}
for (const [at, count] of [[-1, 1], [0, -1], [65535, 2], [65537, 0], [2147483647, 1], [1, 2147483647]]) {
    const bytes = message(at, count);
    for (const artifact of [bytes, new WebAssembly.Module(bytes)])
        assert.throws(bind(artifact, input, send), /literal.*bounds/i);
}
// Uninitialized page padding is not part of the literal segment.
assert.throws(bind(message(1, 1), input, send), /literal.*bounds/i);
assert.throws(bind(message(0, 1, [0xff]), input, send), /literal.*UTF-8/i);
// A precompiled module only exposes the page extent. Still enforce the
// per-literal limit and the physical end of the largest permitted memory.
const maximum = [1, ...leb(128), ...leb(128)];
for (const [at, count] of [[0, (1 << 20) + 1], [(8 << 20) - 1, 2]]) {
    const module = new WebAssembly.Module(message(at, count, [65], maximum));
    assert.throws(bind(module, input, send), /literal.*bounds/i);
}
const nullMessage = image({imports: [["Write", write]], code: [0xd0, text, 0x10, 0]});
assert.throws(bind(nullMessage, input, send), /text.*give.Write/i);
assert.equal(output, "");
for (const [at, count, data, expected] of [
    [0, 0, undefined, ""], [1, 0, [65], ""], [0, 4, [239, 187, 191, 0], "\ufeff\0"],
    [65535, 1, [...new Uint8Array(65535), 90], "Z"]
]) {
    const bytes = message(at, count, data);
    for (const artifact of [bytes, new WebAssembly.Module(bytes)]) {
        output = "";
        const run = bind(artifact, input, send);
        assert.deepEqual(run(), [0, 0]);
        assert.deepEqual(run(), [0, 0]);
        assert.equal(output, expected.repeat(2));
    }
}
const arg = bind(image({run: type([i32], [i32, i32]), code: [0x41, 0, 0x20, 0]}));
assert.equal(arg.length, 1);
for (const args of [[], [1, 2], [0xffffffff], [NaN], [0.5], ["2"], [1n]])
    assert.throws(() => arg(...args), /argument/i);
assert.deepEqual(arg(-2147483648), [0, -2147483648]);
const reader = image({imports: [["Read", read]], code: [0x10, 0]});
assert.throws(() => bind(reader, null), /read/i);
for (const value of [undefined, -2, 256, 0.1, "4", Promise.resolve(5)])
    assert.deepEqual(bind(reader, () => value)(), [6 * 257, 0]);
assert.deepEqual(bind(reader, input)(), [0, 42]);
assert.equal(reads, 1);
console.log("PASS compiled Console import and export types, startup isolation, memory bounds and stream contracts");
