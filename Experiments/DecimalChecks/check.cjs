// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
require("../PipelineJS/scalar.js");

const plans = new Map();
let checks = 0;
for (const line of fs.readFileSync(process.argv[2], "utf8").trim().split("\n")) {
    const {name, plan, raw, reference} = JSON.parse(line);
    if (plan) {
        const document = Buffer.from(plan);
        plans.set(name, [true, false].map(proof => GiveScalar.read(document, {proof})));
        continue;
    }
    for (const run of plans.get(name)) {
        let actual;
        try {
            const value = run(new Uint8Array(Buffer.from(raw, "base64")));
            actual = typeof value === "bigint" ? String(value) : Buffer.from(value).toString("base64");
        } catch (error) {
            if (typeof error.code !== "bigint") throw error;
            actual = "error:" + error.code;
        }
        assert.equal(actual, reference, name + " for " + raw);
        checks++;
    }
}
assert.ok(checks && plans.size);
console.log("PASS " + checks + " JavaScript checks, " + plans.size + " numeric and byte plans");
