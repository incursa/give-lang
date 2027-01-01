// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");

require("../Text/browser.js");
require("../Data/browser.js");

async function main() {
    const dir = process.argv[2];
    const pkg = fs.readFileSync(path.join(dir, "app.json"), "utf8");
    const wasm = fs.readFileSync(path.join(dir, "app.wasm"));
    assert.ok(WebAssembly.validate(wasm), "Not a valid Wasm module");
    const { graph } = JSON.parse(pkg);
    const module = new WebAssembly.Module(wasm);
    const local = new Set(["Const", "ReadText", "Select", "Copy", "Add", "Sub", "Mul", "Div", "Mod", "Less"]);
    const names = [...new Set(graph.nodes.map(n => n.op).filter(op => !local.has(op)))];
    assert.deepEqual(WebAssembly.Module.imports(module), names.map(name => ({module: "bcl", name, kind: "function"})));
    assert.deepEqual(WebAssembly.Module.exports(module), [{name: "eval", kind: "function"}]);
    const bcl = Object.fromEntries(names.map(name => [name, () => assert.fail("Unexpected import " + name)]));
    const evaluate = new WebAssembly.Instance(module, {bcl}).exports.eval;
    assert.equal(evaluate.length, 3);
    const hostOnly = graph.nodes.filter(n => n.op === "ReadText" || n.op === "Select").map(n => n.id);
    for (const id of [-2147483648, -1, 0, ...hostOnly, graph.nodes.length + 1, 2147483647])
        assert.throws(() => evaluate(id, 0, 0), WebAssembly.RuntimeError);
    const reports = [];
    for (const { text, options } of JSON.parse(fs.readFileSync(0, "utf8"))) {
        const events = [];
        const report = await globalThis.runData(wasm, graph, text, {
            demand: "prefetch",
            ...options,
            observe: event => events.push({ ...event }),
        });
        assert.deepEqual(report.events, events, "Observed events differ from drained report");
        reports.push(report);
    }
    assert.deepEqual(graph, JSON.parse(pkg).graph, "A run changed the compiled graph");
    process.stdout.write(JSON.stringify(reports));
}

main().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
