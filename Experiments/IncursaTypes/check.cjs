// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../PipelineJS/scalar.js");

const plans = new Map();
let checks = 0;
function record(value) {
    const fields = Object.fromEntries(Object.entries(value.fields)
        .map(([key, v]) => [key, typeof v === "boolean" ? v : BigInt(v)]));
    return {type:value.type, fields};
}
for (const line of fs.readFileSync(process.argv[2], "utf8").trim().split("\n")) {
    const {name, plan, input, expected, error} = JSON.parse(line);
    if (plan) {
        plans.set(name, [false,true].map(proof => GiveScalar.read(Buffer.from(plan), {proof})));
        continue;
    }
    for (let mode = 0; mode < 2; mode++) {
        const run = n => plans.get(n)[mode];
        const evaluate = () => name === "Price"
            ? run("Charge")(run("Money")(record(input))) : run(name)(record(input));
        if (expected === null) assert.throws(evaluate, e => e.code === BigInt(error));
        else {
            const actual = evaluate();
            assert.deepEqual({type:actual.type, fields:{...actual.fields}}, record(expected));
        }
        checks++;
    }
}
assert.equal(plans.size, 4);
assert.equal(checks, 18536);
console.log("PASS " + checks + " JS domain comparisons including fault categories");
