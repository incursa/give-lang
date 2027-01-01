// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/local-tee.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const dotnet = (...args) => execFileSync("dotnet",args);
const hash = b => createHash("sha256").update(b).digest("hex");
const min = -2147483648, max = 2147483647;

function source(name,body) {
    const src = file(name+".gv");
    fs.writeFileSync(src,body);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    return src;
}

// Decode the one-function integer kernels below at instruction boundaries.
// Local numbers and signed constants can themselves contain opcode bytes.
function inspect(bytes) {
    let p = 8;
    function leb() {
        let n = 0;
        for (let shift=0; shift<35; shift+=7) {
            const b = bytes.readUInt8(p++);
            n += (b & 127) * 2**shift;
            if (!(b & 128)) return n;
        }
        assert.fail("unexpected long immediate");
    }
    while (bytes.readUInt8(p++) !== 10) {
        const size = leb();
        p += size;
    }
    const size = leb(), end = p+size;
    assert.equal(leb(),1);
    const length = leb();
    assert.equal(p+length,end);
    for (let groups=leb(); groups>0; groups--) {
        leb();
        assert.equal(bytes[p++],0x7e);
    }
    const tees = [];
    let previous, index, reread = false;
    while (p<end) {
        const op = bytes[p++];
        let arg;
        if ([0x20,0x21,0x22,0x41,0x42,0x0d].includes(op)) arg = leb();
        else if (op===0x03 || op===0x04) assert.equal(bytes[p++],0x40);
        else assert([0x05,0x0b,0x0f,0x45,0x50,0x51,0x52,0x53,0x55,0x57,0x59,
            0x7c,0x7d,0x7f,0x83,0xa7,0xac].includes(op),"unexpected opcode "+op.toString(16));
        if (op===0x22) tees.push(arg);
        if (op===0x20 && arg===index) {
            assert.notEqual(previous,0x21,"redundant set/get for local "+arg);
            if (previous===0x22) reread = true;
        }
        previous = op;
        index = arg;
    }
    assert.equal(p,end);
    return {tees,reread};
}

// Rows are input, status, result and number of admitted loop visits.
function check(name,src,rows) {
    const plan = file(name+".json"), kernel = file(name+"-kernel");
    const bytes = dotnet(compiler,"project-plan",src);
    fs.writeFileSync(plan,bytes);
    dotnet(compiler,"compile-plan","--target","cil,wasm",plan,kernel);
    const read = f => fs.readFileSync(path.join(kernel,f));
    const wasm = read("GiveNumeric.wasm"), api = JSON.parse(read("api.json"));
    assert.equal(api.schema,"give.numeric.v1");
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,"int");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.assemblySha256,hash(read("GiveNumeric.dll")));
    assert.equal(api.wasmSha256,hash(wasm));
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const {tees,reread} = inspect(wasm);
    if (name==="Postage") {
        // The old 102-byte module teed the successful precondition for
        // an unread copy. Its one remaining local now holds the price.
        assert.equal(api.planSha256,"546ed162cc02f38a40d528282b0581ef22e2a27bb8812f34f16d35afe6439692");
        assert.equal(api.wasmSha256,"02feef65486f4063710e697c5280c8a30a4e8672632c2459ef83992cc581c8a7");
        assert.equal(wasm.length,90);
        assert.deepEqual(tees,[]);
    } else assert(tees.length>0);
    if (name==="Reuse") assert(reread,"the next get must still duplicate the value");
    if (name==="Wide") assert(tees.some(i=>i>=128),"missing multi-byte local");

    for (const proof of [false,true]) {
        let visits;
        const scalar = GiveScalar.read(bytes,{proof,observeIteration:e=>{ if (e.phase==="visit") visits++; }});
        for (const [n,status,value=0,count=0] of rows) {
            visits = 0;
            if (status) assert.throws(()=>scalar(BigInt(n)),{code:BigInt(status)});
            else assert.equal(scalar(BigInt(n)),BigInt(value));
            assert.equal(visits,count,name+" visits "+n);
        }
    }
    const cases = [...rows,[min-1,5],[max+1,5],rows[0]];
    for (const [n,status,value=0] of cases)
        assert.deepEqual(run(BigInt(n)),[status,BigInt(value)],name+" Wasm "+n);
    const input = cases.map(([n])=>n+"\n").join("");
    const expected = cases.map(([,status,value=0])=>status+","+value+"\n").join("");
    const batch = (...args) => execFileSync("dotnet",args,{input,encoding:"utf8"});
    assert.equal(batch(host,plan),expected,name+" checked");
    fs.writeFileSync(path.join(kernel,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const app = file(name+"-app");
    dotnet("build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+kernel,"--artifacts-path",file(name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,cases.length,"ABI rows",tees.length,"local.tee",wasm.length,"bytes");
}

// At max the unused addition would overflow before the division fault.
// Breaking on visit three must skip the zero divisor on that same visit.
check("Reuse",source("Reuse",`namespace Reuse;
public int main(int n) {
    var twice = n + 1;
    if (n < 0) { return twice + twice; }
    var total = 0;
    for (var i = 0; i < 4; i++) {
        if (i == n) { break; }
        var term = 12 / (2 - i);
        total = total + term + term;
    }
    return total;
}`),[
    [-2,0,-2],[min,1],[-1,0,0],[0,0,0,1],[1,0,12,2],[2,0,36,3],[3,2,0,3],[max,2,0,3]
]);

// Keep each expression within source limits while crossing local 127.
const names = Array.from({length:66},(_,i)=>"v"+(i+1));
check("Wide",source("Wide",`namespace Reuse; public int main(int n){
    ${names.map((s,i)=>"var "+s+" = n + "+(i+1)+";").join("\n")}
    var a = ${names.slice(0,33).join("+")};
    return a+${names.slice(33).join("+")};
}`),[[0,0,2211],[-33,0,33],[min,1],[max,1]]);

check("Postage","examples/generics/Postage.gv",[
    [1,0,75],[0,4],[-1,4],[50,0,75],[51,0,120],[max,0,120]
]);
