// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/choices.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {execFileSync} = require("node:child_process");

const output = path.resolve(process.argv[2]);
fs.mkdirSync(output);
function check(name, body, cases) {
    const source = path.join(output, name + ".gv");
    const build = path.join(output, name);
    fs.writeFileSync(source, `namespace Tables;
        private const bytes T = Unhex("0080ff31");
        private const bytes U = Unhex("07");
        public int main(int n) { ${body} }
    `);
    fs.writeFileSync(source + ".json", JSON.stringify({schema:"give.project.v3", source:path.basename(source)}));
    execFileSync("./give", ["compile", "--target", "cil,wasm", source, build]);
    const mod = new WebAssembly.Module(fs.readFileSync(path.join(build, "GiveNumeric.wasm")));
    assert.deepEqual(WebAssembly.Module.imports(mod), []);
    assert.deepEqual(WebAssembly.Module.exports(mod), [{name:"run", kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const [n, status, value] of cases)
        assert.deepEqual(run(BigInt(n)), [status, BigInt(value)], name + " input " + n);
}

// The chosen table supplies both the length and the static load offset.
check("Last", "var x=if(n==0){T}else{U}; return x[^1];", [[0,0,49], [1,0,7]]);
check("Guard", "return ByteAt(Require(n>=0,T),n);", [[-1,4,0], [2,0,255], [4,5,0]]);
// Zero skips the division. Other inputs select a view with a different origin.
check("View", "var x=if(n==0){T[2..]}else{T[(1/n)..]}; return x[0];",
    [[0,0,255], [1,0,128], [-1,3,0], [2,0,0]]);
check("Loop", `var s=0; for(var i=0;i<4;i++){
    var x=if(i==n){U}else{T}; s=s+x[0];
} return s;`, [[-1,0,0], [0,0,7], [3,0,7], [4,0,0]]);
console.log("PASS CLI Wasm table selection, guarded reads, selected views and loop visits");
