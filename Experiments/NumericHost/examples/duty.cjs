// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../../PipelineJS/scalar.js");

const bytes = fs.readFileSync(process.argv[2]);
const cases = JSON.parse(fs.readFileSync(0, "utf8"));
function input(line) {
    const [first, until, holiday, opening, workers] = line.split(",").map(BigInt);
    return {type:"Week", fields:{first, until, holiday, opening, workers}};
}
for (const proof of [false,true]) {
    const events = [];
    const run = GiveScalar.read(bytes, {proof, maxIterations:8,
        observeIteration: ({phase, visits, count}) => events.push([phase, visits, count])});
    for (const [line, expected] of cases) {
        const week = input(line);
        const [code, result] = expected.split(",").map(BigInt);
        const count = Math.max(0, Number(week.fields.until - week.fields.first));
        events.length = 0;
        if (code) assert.throws(() => run(week), {name:"RangeError", code}, line);
        else assert.equal(run(week), result, line);
        const visits = events.length - 2;
        assert.ok(visits >= 0 && visits <= Math.min(8,count));
        if (!code) assert.equal(visits, Math.min(8,count), line);
        assert.deepEqual(events, [["open",0,count],
            ...Array.from({length:visits}, (_,i) => ["visit",i+1,count]), ["close",visits,count]], line);
    }
}
const wide = input("-2147483648,2147483647,0,0,2");
assert.throws(() => GiveScalar.read(bytes, {maxIterations:7})(wide), /quota/);
assert.equal(GiveScalar.read(bytes, {maxIterations:8})(wide), 420n);
for (const corrupt of [
    doc => { doc.schema = "give.scalar.v19"; },
    (_,loop) => { loop.inputs.splice(2,1); },
    (_,loop) => { loop.inputs[2] = 1; },
    (_,loop) => { loop.name = loop.name.replace("IterateRange.","Iterate."); }
]) {
    const doc = JSON.parse(bytes);
    const step = doc.body.exports[0].plan.steps.find(s => s.activity.name.startsWith("IterateRange."));
    corrupt(doc,step.activity);
    if (step.activity.name.startsWith("Iterate.")) {
        // Downgrading the operation while retaining a v20 header is noncanonical.
        assert.throws(() => GiveScalar.read(Buffer.from(JSON.stringify(doc))), /schema/);
    } else assert.throws(() => GiveScalar.read(Buffer.from(JSON.stringify(doc))));
}
console.log("PASS independent JS duty, exact signed window, quota and invalid header controls");
