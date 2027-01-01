// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the independent model reader, including the boundary between
// input validation and opening or closing a counted step.
"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../../PipelineJS/scalar.js");

const plan = fs.readFileSync(process.argv[2]);
const rows = JSON.parse(fs.readFileSync(0, "utf8"));
for (const proof of [false, true]) {
    const events = [];
    const run = GiveScalar.read(plan, {proof, maxIterations: 6,
        observeIteration: ({phase, visits, count}) => events.push([phase, visits, count])});
    for (const [line, expected, visits] of rows) {
        const [code, result] = expected.split(",").map(BigInt);
        if (code === 5n) continue; // Rejected by the CSV host before invocation.
        events.length = 0;
        const [days, flag, cost, divisor, number] = line.split(",").map(BigInt);
        const rates = {type: "Rates", fields: {enabled: flag === 1n, cost, divisor}};
        const stamp = {type: "Stamp", fields: {number}};
        const invoke = () => run({type: "Batch", fields: {days, rates, stamp}});
        if (code) assert.throws(invoke, {name: "RangeError", code}, line);
        else assert.equal(invoke(), result, line);
        const count = Math.max(0, Number(days));
        const trace = visits === null ? [] : [
            ["open", 0, count],
            ...Array.from({length: visits}, (_, i) => ["visit", i + 1, count]),
            ["close", visits, count]
        ];
        assert.deepEqual(events, trace, line);
    }
}
console.log("PASS independent JS dispatch, validation, exact visits and close in both modes");
