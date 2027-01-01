// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const [host, file] = process.argv.slice(2);
const bytes = fs.readFileSync(file);
const { steps, result, cases } = JSON.parse(fs.readFileSync(0, "utf8"));

// Trace real Wasm calls with arbitrary signed handles. Returning slot numbers
// would silently accept a backend that hard-coded ordinals instead of operands.
const wasm = new WebAssembly.Module(bytes);
assert.deepEqual(WebAssembly.Module.exports(wasm), [{name: "run", kind: "function"}]);
const names = [...new Set(steps.map(([op]) => op))].sort();
const imports = WebAssembly.Module.imports(wasm);
assert.deepEqual(imports.map(i => i.name).sort(), names);
assert.ok(imports.every(i => i.module === "bcl" && i.kind === "function"));
const handles = [-1979];
const bcl = Object.create(null);
for (const name of names) {
    bcl[name] = (...args) => {
        const [op, ...refs] = steps[handles.length - 1];
        assert.equal(name, op);
        assert.deepEqual(args, refs.map(ref => handles[ref]));
        const next = Math.imul(0x9e3779b1, handles.length);
        handles.push(next);
        return next;
    };
}
const { run } = new WebAssembly.Instance(wasm, { bcl }).exports;
assert.equal(run.length, 1);
assert.equal(run(handles[0]), handles[result]);
assert.equal(handles.length, steps.length + 1);

// Now exercise the same binary through the actual browser host repeatedly.
require(host);
assert.equal(typeof globalThis.runText, "function");
for (const [i, [text, expected]] of cases.entries()) {
    const label = file + " case " + i;
    if (expected === null) {
        assert.throws(() => globalThis.runText(bytes, text),
            error => error instanceof TypeError || error instanceof RangeError, label);
    } else {
        const actual = globalThis.runText(bytes, text);
        assert.ok(actual === expected, label + " output mismatch");
    }
}
