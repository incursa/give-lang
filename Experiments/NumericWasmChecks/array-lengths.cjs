// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root: node Experiments/NumericWasmChecks/array-lengths.cjs tmp/array-length-wasm
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {spawnSync} = require("node:child_process");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out, {recursive:true});
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const max = 1048532;
const activity = (id,form,name,inputs=[],literal=null) => ({
    id,form,name,type:"int",inputs,guards:[],after:[],effect:"pure",resource:null,literal
});
function plan(name,bound,left=true) {
    const steps = [
        activity(1,"argument","Parameter",[],0),
        activity(2,"constant","Const",[],bound),
        activity(3,"apply",name,left ? [1,2] : [2,1])
    ].map(activity => ({activity,previous:null}));
    return {schema:"give.scalar.v19",body:{schema:"monad.computation.v8",
        exports:[{name:"main",plan:{steps,result:3,roots:[3]}}]}};
}
function emit(name,doc) {
    const input = path.join(out,name+".json");
    const dir = path.join(out,name);
    fs.writeFileSync(input,JSON.stringify(doc));
    const p = spawnSync("dotnet",[compiler,"compile-plan","--target","cil,wasm",input,dir],{encoding:"utf8"});
    if (p.error) throw p.error;
    assert.equal(p.status,0,p.stderr);
    const module = new WebAssembly.Module(fs.readFileSync(path.join(dir,"GiveNumeric.wasm")));
    assert.deepEqual(WebAssembly.Module.imports(module),[]);
    assert.deepEqual(WebAssembly.Module.exports(module),[{kind:"function",name:"run"}]);
    return new WebAssembly.Instance(module).exports.run;
}
function check(run,rows) {
    for (const [input,status,value] of rows)
        assert.deepEqual(run(BigInt(input)),[status,BigInt(value)],String(input));
}
check(emit("append",plan("CountAppend",max)),[
    [0,0,1],[max-1,0,max],[max,5,0],[-1,5,0],[-2147483649,5,0]
]);
check(emit("append-zero",plan("CountAppend",0)),[[0,5,0]]);
check(emit("append-over",plan("CountAppend",max+1)),[[0,5,0]]);
check(emit("replace",plan("CountReplace",0)),[
    [1,0,1],[0,3,0],[-1,5,0],[max+1,5,0]
]);
check(emit("replace-index",plan("CountReplace",max,false)),[
    [max-1,0,max],[max,3,0],[-1,3,0]
]);
// An empty batch has no usable average. Its constructor and the lookup
// still run. Projecting the count must leave the division dormant.
const source = spawnSync("dotnet",[compiler,"project-plan","examples/learn/Readings.gv"]);
if (source.error) throw source.error;
assert.equal(source.status,0,source.stderr.toString());
const readings = JSON.parse(source.stdout);
assert.equal(readings.schema,"give.scalar.v19");
const names = readings.body.exports[0].plan.steps.map(s => s.activity.name);
for (const name of ["CountAppend","CountReplace","Div","ColumnGet.int"]) assert(names.includes(name),name);
const batches = [[-2147483648,4,0],[-1,4,0],[0,0,-1],[1,0,120],[7,0,17],[121,0,0],[2147483647,0,0]];
check(emit("readings",readings),batches);
require("../PipelineJS/scalar.js");
for (const proof of [false,true]) {
    const run = GiveScalar.read(source.stdout,{proof});
    for (const [n,code,answer] of batches) {
        if (code) assert.throws(() => run(BigInt(n)),{code:BigInt(code)});
        else assert.equal(run(BigInt(n)),BigInt(answer));
    }
}
console.log("PASS checked array-length Wasm bounds, ABI, profiles and lazy Readings in JS and Wasm");
