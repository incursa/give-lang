// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Valid Wasm can still be a bad host binding. Keep these inputs independent
// of all three emitters and prove rejection before any read or observation.
"use strict";
const assert = require("node:assert/strict");
require("../Text/browser.js");
require("../Data/browser.js");
require("../PlanBrowser/browser.js");

const i32 = 0x7f, f32 = 0x7d;
const get = n => [0x20, n], call = n => [0x10, n];
const name = text => [text.length, ...Buffer.from(text)];
const signature = (count, result = i32, arg = i32) => [0x60, count, ...Array(count).fill(arg), 1, result];

function kernel(label, arity, {imports = [], code = get(0), type = signature(arity), extra, memory, start} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    function section(id, payload) {
        assert.ok(payload.length < 128);
        bytes.push(id, payload.length, ...payload);
    }
    const types = [...imports.map(i => i[1]), type], bodies = [code];
    if (start) { types.push([0x60, 0, 0]); bodies.push([0x00]); } // trap if instantiated
    section(1, [types.length, ...types.flat()]);
    if (imports.length) section(2, [imports.length, ...imports.flatMap(([key, , owner = "bcl"], i) =>
        [...name(owner), ...name(key), 0, i])]);
    section(3, [bodies.length, ...bodies.map((_, i) => imports.length + i)]);
    if (memory) section(5, [1, 1, 1, 1]);
    const exports = [[...name(label), 0, imports.length]];
    if (extra) exports.push([...name("extra"), 0, imports.length]);
    section(7, [exports.length, ...exports.flat()]);
    if (start) section(8, [imports.length + 1]);
    section(10, [bodies.length, ...bodies.flatMap(body => [body.length + 2, 0, ...body, 11])]);
    const image = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(image), "Invalid Wasm fixture");
    return image;
}

function textCases() {
    const trim = ["Trim", signature(1)], text = options => kernel("run", 1, options);
    const valid = text({imports: [trim], code: [...get(0), ...call(0)]});
    const buffer = Buffer.concat([Buffer.of(3), valid, Buffer.of(4)]);
    assert.equal(runText(buffer.subarray(1, -1), " x "), "x");
    assert.equal(runText(valid.buffer, " y "), "y");
    assert.throws(() => runText({buffer: valid.buffer}, "input"), /ArrayBuffer or view/);
    assert.throws(() => runText(valid.subarray(0, -1), "input"), WebAssembly.CompileError);
    for (const [options, error] of [
        [{imports: [trim, trim]}, /duplicate.*Trim/i],
        [{imports: [["Trim", signature(1), "other"]]}, /other\.Trim/],
        [{imports: [["constructor", signature(1)]]}, /bcl\.constructor/],
        [{imports: [["Concat", signature(1)]]}, /signature.*Concat/i],
        [{imports: [["Trim", signature(1, f32)]]}, /i32.*result/],
        [{type: signature(1, f32), code: [0x43, 0, 0, 0, 0]}, /i32.*result/],
        [{type: signature(1, i32, f32), code: [0x41, 0]}, /i32.*parameters/],
        [{type: signature(2)}, /signature.*run/i],
        [{memory: true}, /memory/],
        [{start: true}, /start/],
        [{extra: true}, /export.*extra/],
        [{code: [0x41, 0x7f]}, /handle/],
        [{code: [0x41, 1]}, /handle/]
    ]) assert.throws(() => runText(text(options), " input "), error);
}

async function dataCases() {
    const graph = {result: 2, nodes: [
        {id: 1, kind: "text", op: "ReadText", inputs: [], guards: [], after: [], resource: "rate"},
        {id: 2, kind: "text", op: "Trim", inputs: [1], guards: [], after: []}
    ]};
    const trim = ["Trim", signature(1)], data = options => kernel("eval", 3, options);
    let attempts = 0;
    const options = {read() { attempts++; return " 42 "; }, observe() { attempts++; }};
    for (const [image, error] of [
        [data(), /Missing Wasm import bcl.Trim/],
        [data({imports: [trim, ["Utf8", signature(1)]]}), /bcl\.Utf8/],
        [data({imports: [["Trim", signature(2)]]}), /signature.*Trim/i],
        [data({imports: [trim], type: signature(2)}), /signature.*eval/i],
        [data({imports: [trim], extra: true}), /export.*extra/],
        [data({imports: [trim], memory: true}), /memory/],
        [data({imports: [trim], start: true}), /start/]
    ]) await assert.rejects(runData(image, graph, "", options), error);
    assert.equal(attempts, 0);
    const run = code => runData(data({imports: [trim], code}), graph, "", options);
    const trimCall = [...get(1), ...call(0)];
    assert.equal((await run(trimCall)).result, "42");
    for (const code of [get(0), [...get(0), ...call(0)], [...trimCall, 0x1a, ...trimCall],
        [...trimCall, 0x1a, ...get(1)]]) {
        const report = await run(code);
        assert.equal(report.success, false);
        assert.equal(report.result, null);
        assert.match(report.events.find(e => e.kind === "failed").error, /data (import|handle)/);
        assert.equal(report.events.at(-1).live, 0);
    }

    // A managed import returning an integer must still run exactly once.
    // A different integer must never reach a later operation.
    const lengths = {result: 2, nodes: [
        {id: 1, kind: "int", op: "Length", inputs: [0], guards: [], after: []},
        {id: 2, kind: "text", op: "FormatInt", inputs: [1], guards: [], after: []}
    ]};
    const imports = [["Length", signature(1)], ["FormatInt", signature(1)]];
    const measure = code => runData(data({imports, code: [
        ...get(0), 0x41, 1, 0x46, 0x04, i32, ...code, 0x05, ...get(1), ...call(1), 0x0b
    ]}), lengths, "abcd");
    const lengthCall = [...get(1), ...call(0)];
    assert.equal((await measure(lengthCall)).result, "4");
    for (const code of [[0x41, 4], [...lengthCall, 0x41, 1, 0x6a], [...lengthCall, 0x1a, ...lengthCall]]) {
        const report = await measure(code);
        assert.equal(report.success, false);
        assert.equal(report.result, null);
        assert.match(report.events.find(e => e.kind === "failed").error, /data import/);
        assert.equal(report.events.at(-1).live, 0);
    }
}

async function planCases() {
    const step = (id, form, name, inputs, literal, effect = "pure") => ({previous: null,
        activity: {id, form, name, inputs, literal, type: "int", effect, resource: null, guards: [], after: []}});
    const steps = [step(1, "argument", "Parameter", [], 0), step(2, "apply", "host.Probe", [1], null, "read"),
        step(3, "apply", "Add", [1, 2], null)];
    const doc = {schema: "monad.computation.v1", exports: [{name: "Sum", plan: {result: 3, roots: [3], steps}}]};
    let attempts = 0;
    const run = bytes => runPlan(doc, bytes, "Sum", [5], {Probe() { attempts++; return 7; }},
        {observe() { attempts++; }});
    const sum = options => kernel("Sum.3", 2, options);
    for (const [image, error] of [
        [kernel("Sum.2", 2), /export.*Sum\.2/],
        [sum({extra: true}), /export.*extra/],
        [sum({type: signature(1)}), /signature.*Sum\.3/],
        [sum({type: signature(2, i32, f32), code: [0x41, 0]}), /i32.*parameters/],
        [sum({type: signature(2, f32), code: [0x43, 0, 0, 0, 0]}), /i32.*result/],
        [sum({imports: [["Trim", signature(1)]]}), /import.*Trim/],
        [sum({memory: true}), /memory/],
        [sum({start: true}), /start/]
    ]) await assert.rejects(run(image), error);
    const other = structuredClone(doc.exports[0]);
    other.name = "Other";
    doc.exports.push(other);
    await assert.rejects(run(sum()), /Missing Wasm export Other\.3/);
    doc.exports.pop();
    assert.equal(attempts, 0);
    assert.equal((await run(sum({code: [...get(0), ...get(1), 0x6a]}))).result, 12);
}

async function check() {
    textCases();
    await dataCases();
    await planCases();
    console.log("PASS kernel signatures, hidden memory and startup rejection, host handles and preflight before effects");
}
check().catch(error => { console.error(error); process.exitCode = 1; });
