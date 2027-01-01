// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const {observe, observeStandalone, refusalOffset, verifyExecution} = require("./observe.js");
const {select} = require("./browser.cjs");
const {bundleFiles} = require("./bundle.cjs");

// An independent identity program. main(n) returns n and run(n) returns [0,n].
// Its two bodies allow one export to be corrupted while the other stays valid.
function program(main = "2000", run = "41002000") {
    return Buffer.from("0061736d01000000" +
        "010c0260017f017f60017f027f7f" +
        "0303020001" +
        "070e02046d61696e00000372756e0001" +
        "0a0d020400" + main + "0b0600" + run + "0b", "hex");
}

const source = "int main(int n){return n;}";
const good = {id: "identity", source, samples: [7, -3].map(input => ({input, status: 0, expected: input}))};
const bad = {
    id: "identity/unknown", source: source.replace("return n", "return m"), samples: [],
    reject: {positive: good.id, start: source.lastIndexOf("n"), length: 1, code: "MS5105"}
};
const ok = {bytes: program(), result: {status: 0, value: 7, error: null}};

test("both exports and the worker result are checked", () => {
    assert.deepEqual(observe(good, ok), {state: "executed", samples: 2});
    assert.throws(() => observe(good, {...ok, bytes: program("4100")}), /Wrong main/);
    assert.throws(() => observe(good, {...ok, bytes: program("2000", "41004100")}), /run\(7\)/);
    assert.throws(() => observe(good, {...ok, result: {...ok.result, value: 8}}), /Wrong worker/);
    const altered = {...good, samples: [good.samples[0], {...good.samples[1], expected: 3}]};
    assert.throws(() => observe(altered, ok), /run\(-3\)/);
});

test("a reported fault cannot substitute for a trapping main", () => {
    const overflow = {...good, samples: [{input: 7, expected: 0, status: 1}]};
    const fault = {status: 1, value: 0, error: "Overflow"};
    assert.throws(() => observe(overflow, {bytes: program("2000", "41014100"), result: fault}), /to trap/);
    assert.throws(() => observe(overflow, {bytes: program("2000", "41024100"), result: fault}), /run\(7\)/);
    assert.equal(observe(overflow, {bytes: program("0001", "41014100"), result: fault}).state, "executed");
});

test("a refusal needs the valid neighbor and the correct location", () => {
    const reply = {offset: bad.reject.start};
    assert.equal(observe(good, reply).state, "unsupported");
    assert.equal(observe(bad, reply, false).state, "unverified");
    assert.equal(observe(bad, reply, true).state, "refused");
    assert.throws(() => observe(bad, {offset: reply.offset - 1}, true), /UTF-16/);
    assert.throws(() => observe(bad, ok, false), /invalid source/);
});

test("worker and publication failures cannot count as refusals", () => {
    for (const reply of [
        {problem: "failure"}, {arity: 2}, {offset: -1}, {offset: 0.5}, {offset: good.source.length + 1},
        {offset: 0, bytes: ok.bytes}, {offset: 0, problem: "failure"}
    ]) assert.throws(() => observe(bad, reply, false));
    assert.throws(() => observe(good, {...ok, bytes: ok.bytes.subarray(1)}), /Invalid WebAssembly/);
});

test("filtering retains the positive control and rejects empty or corrupt inputs", () => {
    assert.deepEqual(select([good, bad], bad.id), [good, bad]);
    assert.throws(() => select([], ""), /No cases/);
    assert.throws(() => select([good], "unknown"), /No cases/);
    assert.throws(() => select([good, good], ""), /duplicate/);
    assert.throws(() => select([bad], ""), /Invalid refusal/);
    assert.throws(() => select([{...good, samples: []}], ""), /Malformed/);
    assert.throws(() => select([{...good, samples: [{input: 2147483648, status: 0, expected: 0}]}], ""),
        /Invalid sample/);
});

test("the standalone adapter must publish either a program or a refusal", async () => {
    const emitted = {bytes: ok.bytes, offset: -1};
    const refused = {bytes: new Uint8Array(), offset: bad.reject.start};
    const load = async bytes => {
        assert.equal(bytes, ok.bytes);
        return {evaluate: value => ({status: 0, value, error: null})};
    };
    assert.equal((await observeStandalone(good, emitted, load)).state, "executed");
    assert.equal((await observeStandalone(bad, refused, load, false)).state, "unverified");
    assert.equal((await observeStandalone(bad, refused, load, true)).state, "refused");
    await assert.rejects(observeStandalone(bad, emitted, load, true), /invalid source/);
    await assert.rejects(observeStandalone(good, {...emitted, offset: 0}, load), /alongside/);
    await assert.rejects(observeStandalone(good, {...refused, offset: -1}, load), /Invalid refusal/);
    await assert.rejects(observeStandalone(bad, {offset: 0}, load, true), /Missing compiler bytes/);
});

test("the editor location must belong to this exact edit and count UTF-16 units", () => {
    const source = "one\r\n🎸x";
    class Refusal extends Error {
        locationFor(text) { return text === source ? {offset: 7, line: 2, column: 3} : null; }
    }
    const issue = new Refusal();
    assert.equal(refusalOffset(issue, source, Refusal), 7);
    assert.throws(() => refusalOffset(issue, source + "!", Refusal), /different edit/);
    issue.locationFor = text => text === source ? {offset: 7, line: 2, column: 2} : null;
    assert.throws(() => refusalOffset(issue, source, Refusal), /column/);
    issue.locationFor = () => ({offset: 7, line: 2, column: 3});
    assert.throws(() => refusalOffset(issue, source, Refusal), /different edit/);
    const legacy = new SyntaxError("Give rejected the program at UTF-16 offset 7");
    assert.equal(refusalOffset(legacy, source), 7);
    assert.throws(() => refusalOffset(legacy, source, Refusal), SyntaxError);
    assert.throws(() => refusalOffset(new Error(legacy.message), source), /Give rejected/);
});

test("editor results keep zero, failure and missing output distinct", async () => {
    const edit = {...good, samples: [
        {input: 2, expected: 0, status: 0}, {input: 0, expected: 0, status: 2}
    ]};
    const run = input => input === 2n ? {output: "0", diagnostics: []} :
        {output: "", diagnostics: ["DivisionByZero"]};
    await verifyExecution(edit, run);
    await assert.rejects(verifyExecution(edit, () => run(2n)), /identity\(0\)/);
    await assert.rejects(verifyExecution(edit, () => run(0n)), /identity\(2\)/);
    await assert.rejects(verifyExecution(edit, input => input ? run(input) :
        {output: "0", diagnostics: ["DivisionByZero"]}), /identity\(0\)/);
    await assert.rejects(verifyExecution(edit, input => input ? run(input) :
        {output: "", diagnostics: ["Overflow"]}), /identity\(0\)/);
});

test("the editor serves only its compiler profile and requires every matching adapter", () => {
    const common = ["entry.mjs", "playground.mjs"];
    const editor = ["compilerBackend.mjs", "compilerDiagnostics.mjs"];
    const legacy = [...common, "backend.mjs", "BrowserWasm.mjs", "compiler.wasm", "offset.wasm"];
    const hosted = [...legacy, ...editor, "compiler.mjs"];
    const standalone = [...common, ...editor, "give-compiler.wasm", "BrowserWasm.Standalone.mjs"];
    for (const files of [legacy, hosted, standalone]) {
        const actual = bundleFiles(new Set([...files, "compiler.json", "private.mjs"]));
        assert.deepEqual(new Set(actual), new Set(files));
    }
    for (const file of standalone) {
        const missing = new Set(standalone);
        missing.delete(file);
        assert.throws(() => bundleFiles(missing), /Missing browser artifact/);
    }
    assert.throws(() => bundleFiles(new Set([...legacy, "compilerBackend.mjs"])), /compilerDiagnostics/);
    assert.throws(() => bundleFiles(new Set([...legacy, ...editor])), /compiler\.mjs/);
});
