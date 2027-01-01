// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run against the generated app packages, independently of the CIL scheduler.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
require("./browser.js");

const dir = path.resolve(__dirname, "../../tmp/apps/calculator");
const {graph, manifest, wasmHash} = JSON.parse(fs.readFileSync(path.join(dir, "app.json")));
const bytes = fs.readFileSync(path.join(dir, "app.wasm"));
const evaluate = bindAppWasm(bytes);
for (const id of [-2147483648, -1, graph.nodes.length, 2147483647])
    assert.equal(evaluate(id, 40, 2), 0);
const index = op => {
    const n = graph.nodes.findIndex(node => node.op === op);
    assert.notEqual(n, -1);
    return n;
};
assert.equal(evaluate(index("add"), 2147483647, 1), -2147483648);
assert.equal(evaluate(index("div"), -2147483648, -1), -2147483648);
assert.equal(evaluate(index("mod"), -2147483648, -1), 0);
assert.equal(evaluate(index("div"), 12, 0), 0);
assert.equal(evaluate(index("mod"), 12, 0), 0);

// Build well-formed alternatives. A start function would trap on instantiation.
function image({params = [127, 127, 127], result = 127, memory, start, imported, extra, hidden, trap} = {}) {
    const module = [0, 97, 115, 109, 1, 0, 0, 0];
    const section = (id, data) => module.push(id, data.length, ...data);
    section(1, [start ? 2 : 1, 96, params.length, ...params, 1, result, ...start ? [96, 0, 0] : []]);
    if (imported) section(2, [1, 1, 97, 1, 98, 0, 0]);
    if (!imported) section(3, start ? [2, 0, 1] : hidden ? [2, 0, 0] : [1, 0]);
    if (memory) section(5, [1, 1, 1, 1]);
    section(7, [extra ? 2 : 1, 4, ...Buffer.from("eval"), 0, 0, ...extra ? [1, 120, 0, 0] : []]);
    if (start) section(8, [1]);
    const body = trap ? [0, 0, 11] : result === 127 ? [0, 65, 0, 11] : [0, 67, 0, 0, 0, 0, 11];
    if (!imported) section(10, [start || hidden ? 2 : 1, body.length, ...body, ...start || hidden ? [3, 0, 0, 11] : []]);
    const data = Uint8Array.from(module);
    assert.ok(WebAssembly.validate(data), "Invalid app test image");
    return data;
}

async function check() {
    assert.equal(bindAppWasm(image().buffer)(0, 1, 2), 0);
    for (const [options, reason] of [
        [{params: [127]}, /signature/],
        [{params: [127, 125, 127]}, /signature/],
        [{result: 125}, /signature/],
        [{extra: true}, /single.*eval/],
        [{memory: true}, /memory/],
        [{imported: true}, /import/],
        [{hidden: true}, /one defined function/],
        [{start: true}, /start/]
    ]) assert.throws(() => bindAppWasm(image(options)), reason);
    assert.throws(() => bindAppWasm(bytes.subarray(0, -1)), WebAssembly.CompileError);

    assert.throws(() => bindAppWasm(image({trap: true}))(7, 1, 2), /trapped at node index 7/);
    for (const args of [[], [0], [0, 1], [0, 1, 2, 3], [0n, 1, 2], [0, 1, 0.5],
        [-2147483649, 0, 0], [0, 2147483648, 0], [0, 0, "2"], [0, 0, NaN]])
        assert.throws(() => evaluate(...args), /three signed i32/);

    const app = {wasm: bytes.toString("base64"), wasmHash};
    const loaded = await loadAppWasm(app);
    assert.equal(loaded(index("add"), 40, 2), 42);
    for (const [patch, reason] of [
        [{wasmHash: undefined}, /SHA-256/],
        [{wasmHash: "0".repeat(64)}, /digest mismatch/],
        [{wasm: 123}, /image/],
        [{wasm: "*"}, /Invalid base64/],
        [{wasm: app.wasm + " "}, /canonical base64/]
    ]) await assert.rejects(loadAppWasm({...app, ...patch}), reason);

    const inputs = Object.fromEntries(manifest.inputs.map(i => [i.name, i.value]));
    const events = [];
    const run = fn => runApp(graph, manifest, fn, inputs, {}, e => events.push(e));
    await assert.rejects(run(null), /eval/);
    for (const [change, reason] of [
        [g => g.version++, /Flow v1/],
        [g => g.nodes = [], /Flow v1/],
        [g => g.nodes = Array(257).fill(g.nodes[0]), /Flow v1/],
        [g => g.nodes[1].id = g.nodes[0].id, /duplicate/],
        [g => g.nodes.at(-1).op = "unknown", /Unsupported operation/],
        [g => g.nodes[index("div")].op = ["div"], /Unsupported operation/],
        [g => delete g.nodes[index("add")].inputs[0], /earlier nodes/],
        [g => g.nodes[1].guards = Array(1), /guard/],
        [g => g.nodes[0].resource = "unknown", /input binding/],
        [g => g.nodes[1].resource = g.nodes[0].resource, /input binding/],
        [g => g.nodes[index("add")].inputs.pop(), /arity/],
        [g => g.nodes[index("add")].inputs[0] = g.nodes.at(-1).id, /earlier nodes/],
        [g => g.nodes[0].order.push("unknown"), /order/],
        [g => g.nodes[0].success.push(g.nodes[0].id), /success/],
        [g => g.nodes[1].guards.push({id: g.nodes[0].id, nonzero: 0}), /guard/],
        [g => g.outputs.result = "missing", /unguarded/],
        [(g, m) => m.outputs.extra = "unused", /unused/],
        [(g, m) => {
            Object.assign(m.inputs[0], {cancelable: true, delayMs: 10});
            g.nodes[1].order.push(g.nodes[0].id);
        }, /cancelable read/]
    ]) {
        const copy = structuredClone({graph, manifest});
        change(copy.graph, copy.manifest);
        await assert.rejects(runApp(copy.graph, copy.manifest, loaded, inputs, {}, e => events.push(e)), reason);
    }
    assert.equal(events.length, 0);
    for (const value of [undefined, 0.5, 2147483648, NaN, 1n])
        await assert.rejects(run(() => value), /i32.*main\//);
    assert.ok(!events.some(e => e.kind === "publish"));
    assert.equal((await run(evaluate)).success, true);
    const mutable = structuredClone(graph);
    const report = await runApp(mutable, manifest, loaded, inputs, {}, () => {
        mutable.nodes.length = 0;
        mutable.outputs.result = "missing";
    });
    assert.equal(report.result, 42);
    console.log("PASS app dispatch bounds, digest, graph, integer, trap and publication checks");
}

check().catch(error => { console.error(error); process.exitCode = 1; });
