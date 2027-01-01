// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/literal-truth.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Give.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const dotnet = (...args) => execFileSync("dotnet",args);
const hash = b => createHash("sha256").update(b).digest("hex");
const min = -2147483648, max = 2147483647;

const project = src => dotnet(compiler,"project-plan",src);

// Hash the concatenated Give plan and .36 assembly digests in hex,
// then the original Wasm digest, before the literal Eqz fold.
const pins = {
    Savings: ["86a5d1d95324eaeca53a0186b20147d3e7bdb4dbf85f415b4c92b8d86e205289",
              "788034f8de814c06660cccc4c027c694d11f79085b2fa572ebe96012e32f02b2"],
    Freight: ["e18b5b1a980788e93548368d06a3440a76ea1b47e5cfe6e41bd1832552579abc",
              "dc7ff977420cd3956625813ad562aff9bfd0148ffa272fc1350f68d79336a62a"],
    Orders: ["ed1f95a43c3910c22ea2e0ef9e0b29e9b665cfe22c0593d30e0ba99e0bb2524d",
             "15b9e7a0035bb2dc9c802288733242d498e0f979d2989b3cc53313861ee1cee9"],
    Charges: ["7fc82a3d276437410f997be11f956d83e141bb8f06a8eeb4f61dfe042e0c86f0",
              "38d883b2a7071f3c3dfaf39ddcac23f4abc63a526346260366f176e31bf0b365"],
    Stop: ["2910e5204f0606af4a29cc01ca749a33cbaae8f54b59cf10ec54539d576c15f2",
           "9a77af223ec41981cce79079ff04a4d462764ce75b33305745c1ce7920665564"],
    Invert: ["1804bafdde76b0fb20538d1b9e0057d53a4ad6d81dd2ff5f3cec99c4be772e8a",
             "0c3857cbc84860dc0e3ed546addc88d7219bad5be69a397cf722b15df1b0e6df"],
    Wide: ["02ecde49d7282032201d9cf62c6ad0b02a7d7687791a634bb9d5f7dc895fede1",
           "72f4ceb6994779616dd2ea1585544467578923c43f2eeab2baee8dd83b80212c"],
    Dynamic: ["a5610d7ddc11f6ffc12060457475b9eb85c4713c3a01e7a10d707f9234768bd1",
              "56caf36882710b17c85ebf5f6d2b4294a8217b99ce59c7547520db5363b3afbb"],
    FrozenKernel: ["b1f53fe1553913d23edbd633cfbfc03a4bfc8a0a77fd9c6788bca8be10463c26",
                   "d77c0701a9c7bd5419b719a4a07c0c00d322827dde34ca1f9e1441507b1f867c"],
};

function length(n) {
    return n<128 ? [n] : [(n&127)|128,...length(n>>>7)];
}

// Reconstruct the original function at decoded loop heads. Only the
// instructions at those sites and their enclosing sizes may differ.
function restore(bytes,sites,flag,tests) {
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
    const header = bytes.subarray(0,p);
    const size = leb();
    assert.equal(p+size,bytes.length);
    assert.equal(leb(),1);
    const bodySize = leb();
    let last = p, tees = 0, loops = 0;
    assert.equal(p+bodySize,bytes.length);
    for (let groups=leb(); groups>0; groups--) {
        leb();
        assert.equal(bytes[p++],0x7e);
    }
    const chunks = [];
    while (p<bytes.length) {
        const op = bytes[p++];
        if (op===0x22) tees++;
        if ([0x20,0x21,0x22,0x41,0x42,0x0d].includes(op)) leb();
        else if (op===0x03 || op===0x04) {
            assert.equal(bytes[p++],0x40);
            if (op===0x03) {
                loops++;
                if (!tests) continue;
                assert.deepEqual(bytes.subarray(p,p+3),Buffer.from([0x42,flag,0x21]));
                chunks.push(bytes.subarray(last,p+1),Buffer.from([flag^(tests&1)]));
                for (let i=0; i<tests; i++) chunks.push(Buffer.from([0x50,0xac]));
                last = p+2;
            }
        } else assert([0x05,0x0b,0x0f,0x45,0x50,0x51,0x52,0x53,0x55,0x57,0x59,
            0x7c,0x7d,0x7f,0x83,0xa7,0xac].includes(op),"unexpected opcode "+op.toString(16));
    }
    assert.equal(loops,sites);
    assert(tees>0,"expected local.tee alongside folded constants");
    if (!tests) return bytes;
    const body = Buffer.concat([...chunks,bytes.subarray(last)]);
    const code = Buffer.concat([Buffer.from([1,...length(body.length)]),body]);
    return Buffer.concat([header,Buffer.from(length(code.length)),code]);
}

function load(name,kernel,bytes,expand) {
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
    const original = expand(wasm);
    assert.equal(hash(api.planSha256+api.assemblySha256),pins[name][0],name+" plan and CIL");
    assert.equal(hash(original),pins[name][1],name+" original Wasm");
    console.log(name,"Wasm bytes",original.length,"->",wasm.length);
    return run;
}

// Rows are input, status, result and number of admitted loop visits.
function check(name,bytes,rows,{sites=1,flag=0,tests=2}={}) {
    const plan = file(name+".json"), kernel = file(name+"-kernel");
    fs.writeFileSync(plan,bytes);
    dotnet(compiler,"compile-plan","--target","cil,wasm",plan,kernel);
    const run = load(name,kernel,bytes,b=>restore(b,sites,flag,tests));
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
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),hash(fs.readFileSync(path.join(kernel,"GiveNumeric.dll"))));
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,cases.length,"ABI rows");
}

const rows = f => [min,-1,0,1,2,3,6,10].map(n=>[n,0,...f(Math.max(0,n))]);
const savings = project("examples/learn/Savings.gv");
check("Savings",savings,rows(n=>[5*n,n]));
check("Freight",project("examples/learn/Freight.gv"),rows(n=>[n ? 4*n+3 : 0,n]));
check("Orders",project("examples/learn/Orders.gv"),rows(n=>{
    const seats = n*(n+1)/2;
    return [5*Math.max(0,seats-1),n+seats];
}),{sites:2});

const source = file("Charges.gv");
fs.writeFileSync(source,`namespace Charges;
public int main(int n) {
    var total = 0;
    for (var i = 0; i < n; i++) {
        total = total + n + 12 / (2 - i);
    }
    return total;
}
`);
fs.writeFileSync(source+".json",JSON.stringify({schema:"give.project.v3",source:"Charges.gv"}));
// Zero trips, ordinary totals, division by zero on trip three and overflow on trip one.
check("Charges",project(source),[
    [min,0,0,0],[0,0,0,0],[1,0,7,1],[2,0,22,2],[3,2,0,3],[4,2,0,3],[max,1,0,1]
]);

// Vary the stop predicate in a real retained plan. One extra Not makes
// the number of zero tests odd, so simply dropping every Eqz must fail.
function variant(change) {
    const doc = JSON.parse(savings);
    const loop = doc.body.exports.find(e=>e.name==="Loop0").plan;
    const steps = loop.steps;
    const truth = steps[3].activity;
    assert.equal(truth.name,"Truth");
    change(loop,steps,truth);
    return Buffer.from(JSON.stringify(doc));
}
const first = rows(n=>n ? [5,1] : [0,0]);
check("Stop",variant((_,steps)=>{ steps[2].activity.literal = 1; }),first,{flag:1});
check("Invert",variant((loop,steps,truth)=>{
    const stop = steps.pop();
    steps.push({activity:{...truth,id:7,name:"Not",inputs:[4]},previous:null});
    stop.activity.id = 8;
    stop.activity.inputs[0] = 7;
    steps.push(stop);
    loop.result = 8;
    loop.roots = [8];
}),first,{flag:1,tests:3});

// 128 ends in 01 in signed LEB. Neither it nor the visit index is a Boolean literal.
check("Wide",variant((_,steps)=>{ steps[2].activity.literal = 128; }),first,{tests:0});
check("Dynamic",variant((_,steps,truth)=>{ truth.inputs = [2]; }),
    rows(n=>[5*Math.min(n,2),Math.min(n,2)]),{tests:0});

const frozen = file("Frozen"), kernel = file("FrozenKernel");
const pin = dotnet(compiler,"freeze","examples/tables/Lookup.gv",frozen).toString().trim();
assert.equal(pin,"bb8f29ca3dbbc390717e8ec1dc63cf9ce861e5d5f8d2e686e1ab3588aae1c97a");
dotnet(compiler,"build-frozen",frozen,pin,kernel);
const lookup = load("FrozenKernel",kernel,fs.readFileSync(path.join(frozen,"reader.json")),b=>b);
for (const [offset,status,value] of [[-1,3,0],[0,0,0],[65536,0,1],[4194303,0,63],[4194304,3,0]])
    assert.deepEqual(lookup(BigInt(offset)),[status,BigInt(value)]);
console.log("PASS frozen image and boundaries");
