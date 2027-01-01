// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");

const moduleBytes = fs.readFileSync("GiveNumeric.wasm");
assert(WebAssembly.validate(moduleBytes));
const compiled = new WebAssembly.Module(moduleBytes);
assert.deepEqual(WebAssembly.Module.imports(compiled), []);
assert.deepEqual(WebAssembly.Module.exports(compiled), [{name: "run", kind: "function"}]);
const {run} = new WebAssembly.Instance(compiled).exports;
assert.equal(run.length, Number(process.argv[2]));

for (const line of fs.readFileSync(0, "utf8").trimEnd().split("\n")) {
    const cells = line.split(",").map(BigInt);
    assert.equal(cells.length, run.length);
    const result = run(...cells);
    assert.equal(result.length, 2);
    assert.equal(typeof result[0], "number");
    assert.equal(typeof result[1], "bigint");
    console.log(result.join(","));
}
