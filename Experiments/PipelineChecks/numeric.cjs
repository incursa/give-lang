// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
require("../PipelineJS/scalar.js");

let count = 0, plans = 0;
for (const line of fs.readFileSync(process.argv[2], "utf8").trim().split("\n")) {
    const {wasm, plan, vectors} = JSON.parse(line);
    const mod = new WebAssembly.Module(Buffer.from(wasm, "base64"));
    assert.deepEqual(WebAssembly.Module.imports(mod), []);
    const {run} = new WebAssembly.Instance(mod).exports;
    const readers = [true, false].map(proof => GiveScalar.read(Buffer.from(JSON.stringify(plan)), {proof}));
    const {steps, result} = plan.body.exports[0].plan;
    const output = steps[result-1].activity.type;
    const arg = steps[0].activity;
    const input = arg.form === "argument" ? arg.type : null;
    const types = input?.startsWith("record.") ?
        input.split(".").slice(2).filter((_,i) => i % 2 === 1) : input ? [input] : [];
    types.forEach((type, i) => {
        for (const invalid of type === "bool" ? [-1n, 2n] :
            type === "int" ? [-2147483649n, 2147483648n] :
            type === "byte" ? [-1n,256n] : type === "ushort" ? [-1n,65536n] :
            type === "uint" ? [-1n,4294967296n] : []) {
            const cells = types.map(() => 0n);
            cells[i] = invalid;
            assert.deepEqual(run(...cells), [5,0n]);
        }
    });
    for (const vector of vectors) {
        const args = vector.input.map(BigInt);
        const expected = [vector.error, BigInt(vector.value)];
        assert.deepEqual(run(...args), expected);
        const field = (n,i) => types[i] === "bool" ? !!n : types[i] === "ulong" ? BigInt.asUintN(64,n) : n;
        let value = field(args[0],0);
        if (input?.startsWith("record.")) {
            const [,type,...fields] = input.split(".");
            value = {type,fields:Object.fromEntries(args.map((n,i) => [fields[i*2], field(n,i)]))};
        }
        for (const read of readers) {
            let observed;
            try {
                const answer = BigInt(input ? read(value) : read());
                if (output === "ulong") assert.equal(BigInt.asUintN(64,answer), answer);
                observed = [0,output === "ulong" ? BigInt.asIntN(64,answer) : answer];
            }
            catch (e) { if (typeof e.code !== "bigint") throw e; observed = [Number(e.code),0n]; }
            assert.deepEqual(observed,expected);
        }
        count++;
    }
    plans++;
}
assert.ok(plans >= 49 && count > 5000);
console.log("PASS", plans, "direct CIL + Wasm programs and",count,"checked .NET, proof and independent JS vectors");
