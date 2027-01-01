// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../../PipelineJS/scalar.js");

const plan = fs.readFileSync(process.argv[2]);
const cases = JSON.parse(fs.readFileSync(0, "utf8"));
function input(line) {
    const [first,until,gap,opening,workers] = line.split(",").map(BigInt);
    return {type:"Aisle", fields:{first,until,gap,opening,workers}};
}
for (const proof of [false,true]) {
    const events = [];
    const price = GiveScalar.read(plan,{proof,maxIterations:10,
        observeIteration: ({phase,visits,count}) => events.push([phase,visits,count])});
    for (const [line, expected] of cases) {
        const aisle = input(line);
        const {first,until} = aisle.fields;
        const [status,value] = expected.split(",").map(BigInt);
        const count = Math.max(0,Number(until-first));
        events.length = 0;
        if (status) assert.throws(()=>price(aisle), {name:"RangeError",code:status},line);
        else assert.equal(price(aisle),value,line);
        const visits = events.length-2;
        assert.ok(visits>=0 && visits<=Math.min(10,count));
        assert.deepEqual(events,[["open",0,count],
            ...Array.from({length:visits},(_,i)=>["visit",i+1,count]),["close",visits,count]],line);
    }
}
const half = input("0,8,-1,100,3");
assert.throws(()=>GiveScalar.read(plan,{maxIterations:3})(half),/quota/);
assert.equal(GiveScalar.read(plan,{maxIterations:4})(half),260n);
const far = input("-2147483648,2147483647,-2147483648,7,2");
assert.throws(()=>GiveScalar.read(plan,{maxIterations:9})(far),/quota/);
assert.equal(GiveScalar.read(plan,{maxIterations:10})(far),487n);
console.log("PASS independent JS packing, guarded one- and two-position steps, empty and full signed ranges");
