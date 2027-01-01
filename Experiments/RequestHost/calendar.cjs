// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Execute the embedded calendar plans with an independent verifier and runner.
// The JSONL host and the retained request planner do not run inside Node.
"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../PipelineJS/scalar.js");

const plans = JSON.parse(fs.readFileSync(process.argv[2], "utf8")).parts;
const parts = Object.fromEntries(plans.map(({ name, plan }) =>
    [name, GiveScalar.read(Buffer.from(JSON.stringify(plan)))]));
const cases = JSON.parse(fs.readFileSync(0, "utf8"));
for (const [raw, ticks, code] of cases.durations) {
    assert.equal(parts["Duration.Check"](raw), BigInt(code), raw);
    const read = () => parts["Duration.Parse"](raw);
    if (code) assert.throws(read, { name: "RangeError", code: BigInt(code) }, raw);
    else assert.deepEqual(read(), { type: "FixedDuration", fields: { ticks: BigInt(ticks) } }, raw);
}
for (const [raw, value] of cases.months) {
    const read = () => parts["Month.Normalize"](raw);
    if (value === null) assert.throws(read, { name: "RangeError", code: 4n }, raw);
    else assert.equal(read(), value, raw);
}
console.log("PASS independent JS calendar", cases.durations.length, "durations", cases.months.length, "months");
