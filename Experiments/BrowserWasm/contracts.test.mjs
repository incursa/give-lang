// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import test from "node:test";
import {argument, checkSource, emitted, imageLimit, result} from "./contract.mjs";
import {compilerImage, execute, programModule, standaloneModule} from "./image.mjs";
import {bindStandalone} from "./bind.mjs";
import {entryImage, image, literalImage, sequenceImage, standaloneImage} from "./fixtures.mjs";

test("standalone compiler memory, segments and entry signatures are fixed before startup", () => {
    const good = standaloneModule(standaloneImage());
    const detailed = standaloneModule(standaloneImage({diagnostic: true}));
    assert.deepEqual(new WebAssembly.Instance(detailed).exports.diagnostic(0), [0, 0]);
    assert.throws(() => standaloneModule(standaloneImage({diagnostic: "alias"})), /entry index/);
    assert.throws(() => standaloneModule(standaloneImage({diagnostic: true, slots: [0, 1]})), /table index/);
    const {memory} = new WebAssembly.Instance(good).exports;
    assert.equal(memory.buffer.byteLength, 1024 * 1024);
    assert.equal(memory.grow(1), 16);
    assert.equal(memory.buffer.byteLength, 17 * 65536);
    for (const limits of [[0, 15], [0, 17], [1, 16, 16], [1, 16, 17], [3, 16, 16], [1, 48, 48], [0, 48], [1, 47, 47], [1, 49, 49], [1, 48, 49], [3, 48, 48]])
        assert.throws(() => standaloneModule(standaloneImage({limits})), /growable, unshared compiler memory/);
    for (const [options, reason] of [
        [{imported: true}, /import-free/], [{start: true}, /start function/],
        [{data: "active"}, /passive data/], [{alias: true}, /entry index/],
        [{missingStatus: true}, /run\(i32\)/], [{privateTypes: [0]}, /table index 0.*anyref.*i32/]
    ]) assert.throws(() => standaloneModule(standaloneImage(options)), reason);
    assert.throws(() => standaloneModule(new Uint8Array(8 * 1024 * 1024 + 1)), /8 MiB/);
    assert.throws(() => standaloneModule(standaloneImage().subarray(0, -1)), /Wasm GC/);
});

test("standalone slots can reuse previously declared producer bodies in order of first use", () => {
    const check = (privateTypes, slots) => standaloneModule(standaloneImage({privateTypes, slots}));
    for (const [types, slots] of [
        [[2], [0, 0, 0]], [[1, 2, 2], [1, 1, 2, 1, 2]],
        [Array(128).fill(1).concat(2, 2), [128, 129, ...Array(128).fill(128)]]
    ]) {
        const module = check(types, slots);
        assert.deepEqual(new WebAssembly.Instance(module).exports.run(1), [0, 0]);
    }
    for (const [types, slots, reason] of [
        [[2, 2], [], /fixed private/],
        [[2, 2], [0, 0], /missing producer/],
        [[2, 2], [1, 0], /table index 1/],
        [[2, 2, 2], [0, 2, 1], /table index 1/],
        [[1, 2], [1, 1, 0], /table index 2/],
        [[2], [0, 1], /table index 1/],
        [[2], [0, 2], /table index 1/],
        [[2, 0], [0, 0, 1], /table index 2.*anyref.*i32/]
    ]) assert.throws(() => check(types, slots), reason);
});

test("the standalone wide word is private and immutable", () => {
    const load = storage => standaloneModule(standaloneImage({storage}));
    assert.ok(load([0x5f, 1, 0x7e, 0]) instanceof WebAssembly.Module);
    for (const type of [[0x5f, 1, 0x7e, 1], [0x5e, 0x7e, 0], [0x5f, 2, 0x7f, 0, 0x7e, 0]])
        assert.throws(() => load(type), /standalone compiler field type/);
    assert.throws(() => load([0x60, 1, 0x7e, 0]), /unsupported Wasm value type/);
});

test("compiler value imports and the fixed private table are checked before binding", () => {
    const check = options => compilerImage(entryImage(options), "compiler.wasm");
    assert.deepEqual(check({}), entryImage());
    const replace = {name: "ReplaceByte", type: 2};
    assert.deepEqual(check(replace), entryImage(replace));
    assert.throws(() => check({...replace, type: 1}), /signature for give.ReplaceByte/);
    for (const [options, reason] of [
        [{module: "other"}, /unexpected.*import/], [{name: "missing"}, /unexpected.*import/],
        [{repeat: true}, /repeated import/], [{type: 1}, /signature for give.box/],
        [{maximum: 2}, /fixed private/], [{element: 0}, /table index 0/],
        [{exported: 0}, /defined run/], [{memory: true}, /section 5/],
        [{wrongSlot: true}, /table index 1.*externref.*i32/], [{alias: true}, /table index 1/]
    ]) assert.throws(() => check(options), reason);
});

test("only a checked one-int entry can cross the browser boundary", () => {
    const raw = image();
    assert.deepEqual(execute(raw, 7n), [0, 42]);
    for (const n of [-2147483648n, 0n, 2147483647n])
        assert.equal(argument(n), Number(n));
    for (const n of [-2147483649n, 2147483648n, 0, NaN, 1.5, null, "5", undefined, true, [1n]])
        assert.throws(() => execute(raw, n), /signed 32-bit/);
    assert.throws(() => programModule(raw.subarray(0, -1)), /valid WebAssembly/);
    for (const value of [null, [], new WebAssembly.Module(raw), new Uint8Array(), new Uint8Array(imageLimit + 1)])
        assert.throws(() => programModule(value), /Wasm image/);
    for (const [options, reason] of [
        [{start: true}, /start function/], [{imported: true}, /import-free/],
        [{global: true}, /section 6 .*global/], [{memory: true}, /section 5/], [{table: true}, /section 4 .*table/],
        [{extra: true}, /export only/], [{input: 126}, /int main/], [{input: 125}, /unsupported Wasm value type 0x7d/],
        [{runType: 126}, /int main/], [{mainType: 126}, /int main/], [{wrongIndex: true}, /int main/]
    ]) assert.throws(() => programModule(image(options)), reason);
    assert.throws(() => compilerImage(raw, "compiler.wasm"), /compiler.wasm is missing Wasm section 2/);
    assert.throws(() => execute(image({trap: true}), 1n), /trapped/);
});

test("unsupported entry arity is distinct from a malformed pair of exports", () => {
    for (const reverse of [false, true]) {
        assert.deepEqual(execute(image({reverse}), 1n), [0, 42]);
        for (const arity of [0, 2, 5, 128]) {
            assert.throws(() => programModule(image({arity, reverse})), error => {
                assert.equal(error.name, "UnsupportedEntry");
                assert.equal(error.arity, arity);
                assert.match(error.message, /Use int main\(int\)/);
                assert.ok(error.message.includes("main takes " + arity + " inputs"));
                return true;
            });
        }
        for (const [options, reason] of [
            [{mainArity: 2}, /main\(i32, i32\) -> i32/],
            [{arity: 2, mainArity: 0}, /run\(i32, i32\) -> \(i32, i32\).*main\(\) -> i32/],
            [{arity: 0, mainType: 126}, /main\(\) -> i64/],
            [{arity: 2, input: 126}, /run\(i64, i64\)/],
            [{arity: 128, runType: 126}, /128 inputs.*\(i32, i64\)/],
            [{wrongIndex: true}, /run\(i32\) -> i32/]
        ]) assert.throws(() => programModule(image({...options, reverse})), error => {
            assert.equal(error.name, "TypeError");
            assert.match(error.message, reason);
            assert.ok(error.message.length < 300);
            return true;
        });
    }
});

test("only the private packed sequence layout can cross internal program calls", () => {
    assert.deepEqual(execute(sequenceImage(), 7n), [0, 42]);
    for (const [options, reason] of [
        [{cell: 127}, /mutable i64/], [{mutable: 0}, /mutable i64/],
        [{repeat: true}, /unsupported Wasm type/], [{port: [0x6e]}, /unsupported Wasm value type/],
        [{port: [0x64, 0]}, /unsupported Wasm value type/], [{expose: true}, /int main/]
    ]) assert.throws(() => programModule(sequenceImage(options)), reason);
});

test("program memory contains complete UTF-16 lengths and Unicode scalar records", () => {
    const pool = [0, 0, 3, 2, 0x61, 0x1f3b8, 2, 1, 0x10ffff];
    const instance = new WebAssembly.Instance(programModule(literalImage(pool)));
    assert.deepEqual(Object.keys(instance.exports).sort(), ["main", "run"]);
    assert.deepEqual(instance.exports.run(0), [0, 42]);
    for (const limits of [[0, 1], [3, 1, 1], [1, 1, 2], [1, 2, 2], [1, 0, 0]])
        assert.throws(() => programModule(literalImage(pool, {limits})), /literal pool/);
    for (const options of [{passive: true}, {offset: 4}, {repeat: true}])
        assert.throws(() => programModule(literalImage(pool, options)), /active literal segment/);
    for (const words of [[1, 1, 0xd800], [1, 1, 0xdfff], [2, 1, 0x110000], [2, 1, 0xffffffff]])
        assert.throws(() => programModule(literalImage(words)), /Invalid Unicode scalar/);
    for (const words of [[0], [0, 0, 1], [1, 2, 42], [0, 0xffffffff]])
        assert.throws(() => programModule(literalImage(words)), /Truncated/);
    for (const words of [[0, 1, 65], [1, 1, 0x10000], [2, 1, 0x61], [1, 0]])
        assert.throws(() => programModule(literalImage(words)), /UTF-16 length/);
    assert.throws(() => programModule(literalImage([])), /literal pool/);
    assert.throws(() => programModule(literalImage(pool, {tail: [1]})), /aligned/);

    const one = 65536 / 4 - 2;
    const words = n => [n, n, ...Array(n).fill(65)];
    assert.deepEqual(execute(literalImage(words(one)), 0n), [0, 42]);
    assert.throws(() => programModule(literalImage(words(one + 1))), /literal pool/);
    assert.deepEqual(execute(literalImage(words(one + 1), {limits: [1, 2, 2]}), 1n), [0, 42]);
});

test("browser status mapping suppresses every fault payload", () => {
    for (const n of [-2147483648, 0, 2147483647])
        assert.deepEqual(result([0, n]), {output: String(n), diagnostics: []});
    const messages = ["Overflow", "Division by zero", "Index or shift out of range", "Contract", "InvalidValue"];
    for (const [i, message] of messages.entries()) {
        const pair = execute(image({status: i + 1, value: 0}), 11n);
        assert.deepEqual(result(pair), {output: "", diagnostics: [message]});
        assert.throws(() => result([i + 1, 17]), /zero payload/);
    }
    for (const bad of [null, [], [0], [0, 1, 2], [6, 0], [-1, 0], [1.5, 0], ["0", 0],
        [0, 1n], [0, Infinity], [0, -2147483649], [0, 2147483648]])
        assert.throws(() => result(bad), TypeError);
});

test("status 5 agrees with the standalone Give runner", async () => {
    const {loadProgram} = await import("../SelfHosting/WasmCompiler/playground.mjs");
    const bytes = image({status: 5, value: 0});
    const program = await loadProgram(bytes);
    const fault = program.evaluate(-1);
    assert.deepEqual(fault, {status: 5, value: 0, error: "InvalidValue"});
    assert.deepEqual(result(execute(bytes, -1n)), {output: "", diagnostics: [fault.error]});
});

test("an invalid program result is rejected before crossing the worker port", () => {
    for (const status of [6, 17, -1])
        assert.throws(() => execute(image({status, value: 0}), 7n), new RegExp("unknown Give status " + status));
    for (const status of [1, 2, 3, 4, 5])
        assert.throws(() => execute(image({status}), 7n), /zero payload/);
    assert.throws(() => result(Object.assign([0, 42], {error: "bad"})), /status and an integer/);
});

test("compiler responses cannot mix program bytes with diagnostics or borrowed storage", () => {
    const source = "int main(int n){return n;}";
    const bytes = image();
    const shared = new Uint8Array(new SharedArrayBuffer(bytes.length));
    const resizable = new Uint8Array(new ArrayBuffer(bytes.length, {maxByteLength: bytes.length + 1}));
    shared.set(bytes);
    resizable.set(bytes);
    const detached = bytes.slice();
    structuredClone(detached, {transfer: [detached.buffer]});
    for (const [reply, reason] of [
        [{bytes, offset: -1, error: "bad"}, /compiler response/],
        [{bytes: new Uint8Array(), offset: 0, status: 1}, /compiler response/],
        [Object.create({bytes, offset: -1}), /compiler response/],
        [{bytes: shared, offset: -1}, /private fixed/], [{bytes: resizable, offset: -1}, /private fixed/],
        [{bytes: detached, offset: 0}, /private fixed/]
    ]) {
        const compile = bindStandalone(() => () => reply, standaloneImage());
        assert.throws(() => compile(source), error => {
            assert.ok(error instanceof TypeError);
            assert.match(error.message, reason);
            return true;
        });
    }
    const span = new Uint8Array(bytes.length + 1);
    span.set(bytes, 1);
    const result = emitted(source, {bytes: span.subarray(1), offset: -1});
    span.fill(0);
    assert.deepEqual(result, bytes);
});

test("compiler traps and failures have no source caret or program result", () => {
    const source = "int main(int n){return n;}";
    for (const [cause, pattern] of [
        [new WebAssembly.RuntimeError("unreachable"), /compiler trapped/],
        [Object.assign(new RangeError("failed"), {status: 2}), /compiler.*status 2/],
        [new Error("invalid output"), /compiler stopped.*invalid output/],
        [null, /Check the compiler files/]
    ]) {
        const run = bindStandalone(() => () => { throw cause; }, standaloneImage());
        assert.throws(() => run(source), error => {
            assert.ok(error instanceof Error && !(error instanceof SyntaxError));
            assert.match(error.message, pattern);
            assert.equal(error.locationFor, undefined);
            return true;
        });
        assert.throws(() => run("bad\ud800"), /Unpaired surrogate/);
    }
});

test("every UTF-16 source boundary matches its original point or fails closed", () => {
    const source = "A\r\n🎸\re\u0301\n\u2028\tβ💡\r\n";
    for (let offset = 0; offset <= source.length; offset++) {
        const prefix = source.slice(0, offset), suffix = source.slice(offset);
        const refuse = () => emitted(source, {bytes: new Uint8Array(), offset});
        if ((prefix.endsWith("\r") && suffix.startsWith("\n")) || !prefix.isWellFormed()) {
            assert.throws(refuse, /invalid UTF-16 error offset/);
            continue;
        }
        const lines = prefix.split(/\r\n?|\n/);
        const expected = {offset, line: lines.length, column: lines.at(-1).length + 1};
        assert.throws(refuse, error => {
            assert.ok(error instanceof SyntaxError);
            assert.equal(error.name, "CompilerRefusal");
            const point = error.locationFor(source);
            assert.deepEqual(point, expected);
            assert.ok(Object.isFrozen(point));
            assert.equal(error.locationFor(source + " "), null);
            assert.equal(error.locationFor(source.normalize()), null);
            return true;
        });
    }
});

test("refusal context describes one scalar without including controls or adjacent source", () => {
    for (const [prefix, expected] of [
        ["\u0000", "U+0000"], ["\t", "U+0009"], ["\u202e", "U+202E"], ["💡", "U+1F4A1"],
        ["\r\n", "end of the line"], [";", 'near ";"'], ["@", 'near "@"'], ["Field1 ", 'near "Field1"']
    ]) {
        const source = "/*🎸*/" + prefix + "private_value";
        assert.throws(() => emitted(source, {bytes: new Uint8Array(), offset: 6}), error => {
            assert.ok(error.message.includes(expected), error.message);
            assert.doesNotMatch(error.message, /[\u0000-\u001f\u202e💡]|private_value/u);
            assert.deepEqual(error.locationFor(source), {offset: 6, line: 1, column: 7});
            return true;
        });
    }
    for (const token of ["<b>word</b>", "a".repeat(32)])
        assert.throws(() => emitted(token, {bytes: new Uint8Array(), offset: 0}), error =>
            error instanceof SyntaxError && !error.message.includes("near") && !error.message.includes(token));
});

test("diagnostic spans belong to the submitted edit and cannot split source characters", () => {
    const source = "x\u{1f4a1}\r\ny";
    const issue = {code: "GB201", message: "Undefined name.", end: 6};
    const refuse = diagnostic => emitted(source, {bytes: new Uint8Array(), offset: 1, diagnostic});
    assert.throws(() => refuse(issue), error => {
        assert.ok(error instanceof SyntaxError);
        assert.equal(error.locationFor(source).offset, 1);
        assert.deepEqual(error.diagnosticFor(source), issue);
        assert.ok(Object.isFrozen(error.diagnosticFor(source)));
        assert.equal(error.diagnosticFor(source + " "), null);
        assert.match(error.message, /GB201.*Undefined name/);
        return true;
    });
    for (const change of [{end: 0}, {end: 2}, {end: 4}, {end: 7}, {end: 1.5}, {code: "bad"},
        {message: " "}, {message: "bad\ntext"}, {message: "x".repeat(513)}, {extra: true}])
        assert.throws(() => refuse({...issue, ...change}), TypeError);
    assert.throws(() => emitted(source, {bytes: image(), offset: -1, diagnostic: issue}), TypeError);
});

test("compiler diagnostics preserve CRLF and UTF-16 offsets including EOF", () => {
    const text = "// 💡\r\n/*🎸*/";
    checkSource(text);
    const refuse = offset => emitted(text, {bytes: new Uint8Array(), offset});
    assert.throws(() => emitted("requires Guard;", {bytes: new Uint8Array(), offset: 0}), /near "requires"/);
    assert.throws(() => refuse(0), /line 1, column 1 \(UTF-16 offset 0\)/);
    assert.throws(() => refuse(7), /line 2, column 1 \(UTF-16 offset 7\)/);
    assert.throws(() => refuse(text.length), /line 2, column 7 \(UTF-16 offset 13\)/);
    for (const offset of [-1, 0.5, "1", undefined, text.length + 1])
        assert.throws(() => refuse(offset), /invalid UTF-16/);
    for (const bad of [null, {}, 2]) assert.throws(() => checkSource(bad), /as text/);
    for (const lone of ["\ud800", "\udc00"])
        assert.throws(() => checkSource("x\r" + lone), /line 2, column 1/);
    checkSource("x".repeat(16384));
    checkSource("x".repeat(16385));
    checkSource("x".repeat(1 << 20));
    checkSource("x".repeat((1 << 20) + 1));
    for (const value of [undefined, {}, {bytes: []}]) assert.throws(() => emitted(text, value), /byte array/);
    assert.throws(() => emitted(text, {bytes: image(), offset: 0}), /both a module/);
    assert.throws(() => emitted(text, {bytes: new Uint8Array(imageLimit + 1), offset: -1}), /1 MiB/);
    const bytes = image(), source = emitted(text, {bytes, offset: -1});
    bytes.fill(0);
    assert.deepEqual(execute(source, 0n), [0, 42]);
});

test("the private arena starts at the first aligned address after validated text", () => {
    const words = [0, 0, 2, 1, 0x1f3b8];
    const arena = {limits: [0, 1], heap: 32};
    assert.deepEqual(execute(literalImage(words, arena), 0n), [0, 42]);
    assert.deepEqual(execute(image({memory: [0, 1], global: 16}), 0n), [0, 42]);
    assert.throws(() => programModule(image({memory: [0, 1], global: 32})), /empty arena/);
    for (const heap of [16, 31, 48, 64])
        assert.throws(() => programModule(literalImage(words, {...arena, heap})), /arena/i);
    for (const limits of [[1, 1, 1], [0, 2]])
        assert.throws(() => programModule(literalImage(words, {...arena, limits})), /literal pool/);
    assert.throws(() => programModule(literalImage([0, 0, 1, 1, 0x1f3b8], arena)), /UTF-16 length/);
});
