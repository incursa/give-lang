"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");
const [modulePath, data, p, t] = process.argv.slice(2);
const passes = Number(p), trials = Number(t);
const compiled = new WebAssembly.Module(fs.readFileSync(modulePath));
assert.deepEqual(WebAssembly.Module.imports(compiled), []);
const {run} = new WebAssembly.Instance(compiled).exports;
assert.equal(run.length, 4);
const labels = fs.readFileSync(data, "utf8").trimEnd().split("\n").map(line => line.split(",").map(BigInt));
assert.equal(labels.length, passes ? 2048 : 1);
const rows = labels.map(([a,b,c,d,status,value]) => {
    const result = run(a,b,c,d);
    assert.deepEqual(result, [Number(status), value]);
    if (!passes) console.log(result.join(","));
    return [a,b,c,d];
});
if (passes) console.log(process.version);
if (passes && trials) for (let trial = -3; trial < trials; trial++) {
    let sum = 0n, statuses = 0, failures = 0;
    const start = process.hrtime.bigint();
    for (let pass = 0; pass < passes; pass++) {
        for (let i = 0; i < rows.length; i++) {
            const row = rows[i];
            const [status,value] = run(row[0],row[1],row[2],row[3]);
            statuses += status;
            failures += Number(status !== 0);
            sum += value;
        }
    }
    const duration = process.hrtime.bigint() - start;
    console.log([trial,duration,1e9,-1,statuses,failures,BigInt.asUintN(64,sum)].join(","));
}
