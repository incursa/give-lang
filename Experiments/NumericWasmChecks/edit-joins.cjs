// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// After Release builds of Library and NumericHost, run from the checkout:
// node Experiments/NumericWasmChecks/edit-joins.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");

const root = path.resolve(process.argv[2]);
fs.mkdirSync(root);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const dotnet = (...args) => execFileSync("dotnet", args);
const hash = data => createHash("sha256").update(data).digest("hex");
const min = -2147483648, max = 2147483647;
const inputs = [min-1, min, ...Array.from({length:21}, (_,i)=>i-10), max, max+1, 1, -1, 0];
const frames = inputs.join("\n")+"\n";
const ok = value => [0, BigInt(value)];
const fault = code => [code, 0n];

function compile(name, body) {
    const source = path.join(root,name+".gv");
    fs.writeFileSync(source,`namespace Probe;
private const int[] Saved = Append(Append(int[](),3),5);
public int main(int n) { ${body} }
`);
    fs.writeFileSync(source+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    return dotnet(compiler,"project-plan",source);
}

function check(name, bytes, oracle) {
    const plan = path.join(root,name+".json");
    const kernel = path.join(root,name+"-kernel");
    fs.writeFileSync(plan,bytes);
    dotnet(compiler,"compile-plan","--target","cil,wasm",plan,kernel);
    const read = file => fs.readFileSync(path.join(kernel,file));
    const api = JSON.parse(read("api.json"));
    assert.equal(api.planSha256,hash(bytes));
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,"int");
    const wasm = read("GiveNumeric.wasm");
    assert.equal(api.wasmSha256,hash(wasm));
    const module = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(module),[]);
    const {run} = new WebAssembly.Instance(module).exports;
    const expected = inputs.map(n=>n<min || n>max ? fault(5) : oracle(n));
    for (const [i,n] of inputs.entries())
        assert.deepEqual(run(BigInt(n)),expected[i],name+" Wasm "+n);

    const app = path.join(root,name+"-jit");
    fs.writeFileSync(path.join(kernel,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    dotnet("build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",
        "-p:KernelDir="+kernel,"--artifacts-path",path.join(root,name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    for (const [kind,args] of [["checked",[host,plan]],["JIT",[path.join(app,"GiveApp.dll")]]]) {
        const lines = execFileSync("dotnet",args,{input:frames,encoding:"utf8"}).trimEnd().split(/\r?\n/);
        assert.deepEqual(lines,expected.map(r=>r.join(",")),name+" "+kind);
    }
    console.log("PASS",name,inputs.length,"inputs each for checked, JIT and Wasm");
}

// A local holding a fixed row on one path may have a dynamic value on another.
// Reuse it as an edit index and read index, including the newly appended slot.
check("Position",compile("Position",`
    var row = if(n < 0){0}else{if(n == 3){1}else{n}};
    var data = if(n == 2){Append(Saved,41)}else{Saved};
    var next = ReplaceAt(data,row,17);
    return next[1]*100+data[row]*10+next[row];`),n=>{
    const at = n<0 ? 0 : n===3 ? 1 : n;
    const old = n===2 ? [3,5,41] : [3,5];
    if (at>=old.length) return fault(3);
    const next = old.slice();
    next[at] = 17;
    return ok(next[1]*100+old[at]*10+next[at]);
});

// Same extent, distinct histories. The first snapshot must survive the second
// write. A later selection either exposes or hides the appended third row.
check("Version",compile("Version",`
    var a = if(n<0){ReplaceAt(Saved,0,11)}else{ReplaceAt(Saved,1,13)};
    var b = ReplaceAt(a,1,17);
    var c = if(n==0){b}else{Append(b,19)};
    var i = if(n==1){2}else{if(n==0){2}else{0}};
    return a[1]*10000+b[0]*100+c[i];`),n=>{
    const a = n<0 ? [11,5] : [3,13];
    const b = [a[0],17];
    const c = n===0 ? b : [...b,19];
    const i = n===0 || n===1 ? 2 : 0;
    return i>=c.length ? fault(3) : ok(a[1]*10000+b[0]*100+c[i]);
});

// An always-invalid fixed write belongs only to the selected branch. Even
// when its index is known, the replacement can fail before the bounds test.
check("Fixed",compile("Fixed",`
    var bad = ReplaceAt(Saved,2,n+1);
    var data = if(n<0){Append(Saved,9)}else{bad};
    return if(n==0){-11}else{data[1]};`),n=>{
    if (n===0) return ok(-11);
    if (n<0) return ok(5);
    return fault(n===max ? 1 : 3);
});

// Observe a failed edit even when a later write overwrites its row. The
// replacement arithmetic precedes validation, which precedes the index check.
const guarded = compile("Order",`
    var i = if(n<0){1}else{n};
    var a = ReplaceAt(Saved,i,12/(n-2));
    var b = ReplaceAt(a,1,27);
    return if(n == -5){71}else{Require(n != -4,b[1])};`);
function order(n, malformed) {
    if (n===-5) return ok(71);
    if (n===-4) return fault(4);
    if (n<min+2) return fault(1);
    if (n===2) return fault(2);
    if (malformed) return fault(5);
    return n>1 ? fault(3) : ok(27);
}
check("Order",guarded,n=>order(n,false));
const broken = JSON.parse(guarded);
const data = broken.body.exports[0].plan.steps.find(s=>s.activity.name==="Bytes").activity;
const payload = Buffer.from(data.bytes,"base64");
payload[8] ^= 1;
data.bytes = payload.toString("base64");
check("Malformed",Buffer.from(JSON.stringify(broken)),n=>order(n,true));
