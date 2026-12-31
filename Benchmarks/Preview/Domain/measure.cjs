"use strict";
const fs = require("node:fs");
const assert = require("node:assert/strict");

const [path, data, passes, observations] = process.argv.slice(2);
const moduleBytes = fs.readFileSync(path);
const compiled = new WebAssembly.Module(moduleBytes);
assert.deepEqual(WebAssembly.Module.imports(compiled), []);
const {run} = new WebAssembly.Instance(compiled).exports;
assert.equal(run.length, 4);
const labels = fs.readFileSync(data, "utf8").trimEnd().split("\n").map(line => line.split(",").map(BigInt));
assert.equal(labels.length, 2048);
const rows = labels.map(([a, b, c, d, status, value]) => {
    assert.deepEqual(run(a, b, c, d), [Number(status), value]);
    return [a, b, c, d];
});
const rounds = Number(passes), trials = Number(observations);
console.log(process.version);
for (let trial = -3; trial < trials; trial++) {
    let sum = 0n, statuses = 0;
    const start = process.hrtime.bigint();
    for (let pass = 0; pass < rounds; pass++) {
        for (let i = 0; i < rows.length; i++) {
            const row = rows[i];
            const [status, value] = run(row[0], row[1], row[2], row[3]);
            statuses += status;
            sum += value;
        }
    }
    const duration = process.hrtime.bigint() - start;
    console.log([trial, duration, 1e9, -1, statuses, BigInt.asUintN(64, sum)].join(","));
}
