// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const fs = require("node:fs");
const assert = require("node:assert/strict");
const runs = new Map();
const cases = fs.readFileSync("results.csv", "utf8").trim().split(/\r?\n/);
for (const row of cases) {
    const [name, word, code, expected] = row.split(",");
    if (!runs.has(name)) {
        const module = new WebAssembly.Module(fs.readFileSync(name + ".wasm"));
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        runs.set(name, new WebAssembly.Instance(module).exports.run);
    }
    assert.deepEqual(runs.get(name)(BigInt(word)), [Number(code), BigInt(expected)], row);
}
console.log("PASS", cases.length, "independent scalar expectations on Wasm");
