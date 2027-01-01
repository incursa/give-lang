// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Independent typed execution. Invalid wire rows are rejected by the CSV hosts
// before an invocation and do not become typed requests here.
"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../../PipelineJS/scalar.js");

const plan = fs.readFileSync(process.argv[2]);
const rows = JSON.parse(fs.readFileSync(0, "utf8"));
for (const proof of [false, true]) {
    const quote = GiveScalar.read(plan, {proof});
    const seen = new Set();
    for (const [line, outcome] of rows) {
        const [code, value] = outcome.split(",").map(BigInt);
        if (code === 5n) continue;
        const [enabled, amount, divisor, shift] = line.split(",").map(BigInt);
        const fields = {approved: enabled === 1n, amount, divisor, shift};
        const read = () => quote({type: "Quote", fields});
        if (code) assert.throws(read, {name: "RangeError", code}, line);
        else assert.equal(read(), value, line);
        seen.add(code);
    }
    assert.deepEqual(seen, new Set([0n, 1n, 2n, 3n, 4n]));
}
console.log("PASS independent JS quote, checked and proof-guided");
