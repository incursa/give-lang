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
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const dotnet = (...args) => execFileSync("dotnet",args);
const hash = b => createHash("sha256").update(b).digest("hex");
const min = -2147483648, max = 2147483647;

const project = src => dotnet(compiler,"project-plan",src);

// .36 pins: hash of the two concatenated hex plan and assembly digests,
// then the original Wasm digest, before the literal Eqz fold.
const pins = {
    Savings: ["9be57ee5509464c6e66094fb544154e51011741dd93aa29f37f6442e6be5b73f",
              "788034f8de814c06660cccc4c027c694d11f79085b2fa572ebe96012e32f02b2"],
    Freight: ["f8ce11ec4ee1496d3a0ea327663fc6337a5ed13ea83d103397295c349356eded",
              "dc7ff977420cd3956625813ad562aff9bfd0148ffa272fc1350f68d79336a62a"],
    Orders: ["08c521198748cfa4e682ef2a300aec00e3d72c619f380481f00dc4f4f677fd3f",
             "15b9e7a0035bb2dc9c802288733242d498e0f979d2989b3cc53313861ee1cee9"],
    Charges: ["ea6d5192b3ff158a073332d938f0d0ce8c28085e9b2fb12853861237a6583714",
              "38d883b2a7071f3c3dfaf39ddcac23f4abc63a526346260366f176e31bf0b365"],
    Stop: ["57261a77577e21f8fefd9512b043a75e85ca1e116758ca8933dd82d44dcf8789",
           "9a77af223ec41981cce79079ff04a4d462764ce75b33305745c1ce7920665564"],
    Invert: ["fff2932c7e3d48c7a8aabdcaf6f31c55cfba2b1d4168e8960dbc66c410f382ad",
             "0c3857cbc84860dc0e3ed546addc88d7219bad5be69a397cf722b15df1b0e6df"],
    Wide: ["4961103b076e68c9460ed7b4fce8ad1ac41a00076c067d05c395d37edacb597f",
           "72f4ceb6994779616dd2ea1585544467578923c43f2eeab2baee8dd83b80212c"],
    Dynamic: ["098ca9768e99d89d0b498b4f7dcc1ebf514027158c758dc3e2f600ba8b26e213",
              "56caf36882710b17c85ebf5f6d2b4294a8217b99ce59c7547520db5363b3afbb"],
    FrozenKernel: ["c684cac693cad5b07504fa1964b5aeb27e82df8a5ea38e1fbaef8d551015d9c8",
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
assert.equal(pin,"79cdb6a2463cab83fea57fa66b3c9a943abe9a39bd584eafe0ec161f88567c07");
dotnet(compiler,"build-frozen",frozen,pin,kernel);
const lookup = load("FrozenKernel",kernel,fs.readFileSync(path.join(frozen,"reader.json")),b=>b);
for (const [offset,status,value] of [[-1,3,0],[0,0,0],[65536,0,1],[4194303,0,63],[4194304,3,0]])
    assert.deepEqual(lookup(BigInt(offset)),[status,BigInt(value)]);
console.log("PASS frozen image and boundaries");
