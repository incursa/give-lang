// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
require("../../PipelineJS/scalar.js");

const plan = fs.readFileSync(process.argv[2]);
const cases = JSON.parse(fs.readFileSync(0, "utf8"));

function input(line) {
    const [days,opening,fee,shares] = line.split(",").map(BigInt);
    return {type:"Rental", fields:{days,opening,fee,shares}};
}

for (const proof of [false,true]) {
    const events = [];
    const close = GiveScalar.read(plan,{proof,maxIterations:39,
        observeIteration: ({phase,visits,count}) => events.push([phase,visits,count])});
    for (const [line, expected] of cases) {
        const request = input(line);
        const [status,value] = expected.split(",").map(BigInt);
        const count = Math.max(0,Number(request.fields.days));
        events.length = 0;
        if (status) assert.throws(()=>close(request),{name:"RangeError",code:status},line);
        else assert.equal(close(request),value,line);
        const visits = events.length - 2;
        if (!status) assert.equal(visits,count);
        assert.ok(visits >= 0 && visits <= count);
        assert.deepEqual(events,[["open",0,count],
            ...Array.from({length:visits},(_,i)=>["visit",i+1,count]),["close",visits,count]],line);
    }
}
const exact = input("3,1000,120,3");
assert.throws(()=>GiveScalar.read(plan,{maxIterations:2})(exact),/quota/);
assert.equal(GiveScalar.read(plan,{maxIterations:3})(exact),1151n);
console.log("PASS independent JS rental, bounded tail calls, skipped charges and exact iteration limits");
