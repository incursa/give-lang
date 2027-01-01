// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// With Release Library and NumericHost built, from the checkout root:
// node Experiments/NumericWasmChecks/exclusive-demand.cjs NEW_DIRECTORY [ARCHIVED_MATCHED]
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const checked = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const cli = (...args) => execFileSync("dotnet",[compiler,...args]);
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const matched = "Benchmarks/Matched";

function build(name,source) {
    const plan = file(name+".json"), dir = file(name);
    const bytes = cli("project-plan",source);
    fs.writeFileSync(plan,bytes);
    cli("compile-plan","--target","cil,wasm",plan,dir);
    const read = f => fs.readFileSync(path.join(dir,f));
    const manifest = read("api.json"), api = JSON.parse(manifest);
    const wasm = read("GiveNumeric.wasm");
    assert.equal(api.schema,"give.numeric.v1");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.assemblySha256,hash(read("GiveNumeric.dll")));
    assert.equal(api.wasmSha256,hash(wasm));
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    return {name,plan,dir,wasm,api,manifest,run:new WebAssembly.Instance(mod).exports.run};
}

// Each row ends in the expected status and payload. Never parse a 64-bit cell via Number.
function verify({name,plan,dir,api,run},rows) {
    const arity = api.leaves.length;
    let input = "", expected = "";
    for (const row of rows) {
        assert.equal(row.length,arity+2);
        const cells = row.slice(0,arity);
        const status = Number(row[arity]), value = BigInt(row[arity+1]);
        assert.deepEqual(run(...cells.map(BigInt)),[status,value],name+" "+cells);
        input += cells.join(",")+"\n";
        expected += status+","+value+"\n";
    }
    const batch = (...args) => execFileSync("dotnet",args,{input,encoding:"utf8"});
    assert.equal(batch(checked,plan),expected,name+" checked");
    const app = file(name+"-app");
    assert([...api.leaves,api.output].every(t=>t==="long" || t==="int"));
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "'+"0".repeat(arity+1)+'"; }\n');
    execFileSync("dotnet",["build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app]);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,rows.length,"rows checked, JIT and standalone Wasm");
}

// Valid and mixed pins come from Matched. MatchedDelta owns the
// independent boundary sets. The archived CSVs are an optional second source.
const pins = {
    capacity: [
        "7ad5935edd722c6dc986ae4ec37328af3a3f9015927f6dbf2b39d36f40e67122",
        "2801325159831d5a2c4799520bfdd72e910a76e9347f67c449c9a501f8e03dea",
        "f125112869effd8098acc74955af36cff63c0d8bf5711fb3a671a5d96700431e"
    ],
    route: [
        "7f1426ee92c6cf1dd35185fa69d357f3dc9690c9f348edb0c4c92a68a42d4a30",
        "5b0d34ef140e718ad52757c9bec0456ec60d8fe3faa3d1adabde1e402f0d6c46",
        "af59d59ffcb9e30667d0ea5b355a29adafc51bd11c720672d4904e80ad848f62"
    ],
    orient: [
        "7a91a4fd0741ad9fd582e3bd8bbb5a070b197eb7ca158b50c2a6607a649fa574",
        "bac17de1f3f7aa853e68d74b20fd950cb0ce5ebdd8d6b048f619ba6c376b06b6",
        "831e965066eb30c9e53acf7dd786a6ecd1a3458bcc89b65d6848e7a1fd6e69fc"
    ],
    alpha: [
        "9459c96edec94c73dc89bbd1c8b79428e9bd7eed1cb2244d3f9af0743d8d35ff",
        "6c7fd2b227f1a37eb0227242184d039a2bd07a83b2070db955138c307e4ad4e2",
        "a14e8526c7302179a58ecaa67db17db3284187e3df50186e51abe5e04a570f88"
    ],
    civil: [
        "23de8084fd4e1837692d6798cf67d906c6bcff9c795f143e46e0497ae61241a6",
        "a64280336e625acfc88bc4d6754584577082fd3fcf9b9c1ce48b050d1e139ad3",
        "c3ef10eda3a0b873a742d1907f43cc56c36327d85824f6f4cb65083651753dd5"
    ],
};
function fixtures(name) {
    const sets = ["valid","mixed","boundary"];
    return sets.flatMap((kind,i) => {
        const relative = kind === "boundary" ? "challenges/"+name+".csv" : name+"/"+kind+".csv";
        const bytes = process.argv[3] ? fs.readFileSync(path.join(process.argv[3],relative)) :
            execFileSync("python3",["-B","-c",`
import sys
from fixtures import labels, csv
from challenge import probes
family,kind = sys.argv[1:]
sys.stdout.buffer.write(csv(probes(family) if kind == "boundary" else labels(family,kind)))
`,name,kind],{cwd:matched});
        assert.equal(hash(bytes),pins[name][i],relative);
        const rows = bytes.toString("ascii").trim().split("\n").map(line=>line.split(",").map(BigInt));
        assert.equal(rows.length,2048);
        return rows;
    });
}

for (const [name,pin] of Object.entries({
    capacity:"48d8c551ce2b108842e5e2938076f8bfc9158d73a1ca233e65a489b4e8ca4ab0",
    route:"b779e7c0e7a0b57197f68eec6792891a9ee33abcf8aa8039e999406b6fd3907a",
    // The earlier Alpha manifest before small constant quotients was
    // 122045a1ddf2d355420d7e121f14352016750ff0e7181c01fefd59e088eafebb.
    alpha:"5bdb50ee67ec6bb10ae7f90efa6da3c2082dd2c8c06e0baac45882c2671355ec",
    orient:"800415f74560c5bfddcf759b4b98bd0875f5b9d3859be9cc6eea041e4d5a3448"
})) {
    const artifact = build(name,matched+"/Give/"+name+".gv.json");
    assert.equal(hash(artifact.manifest),pin,name+" changed");
    verify(artifact,fixtures(name));
}

const civil = build("civil",matched+"/Give/civil.gv.json");
assert.equal(civil.api.planSha256,"84472d40f50e319781c5c61e332e5d5c720b1237eb2b59a7f989b308de46febf");
assert.equal(civil.api.wasmSha256,"4fd18b04d00a17be233e1f9c8a37f24ef031b76ee16f890741e3a28358c2c167");
// Prior Civil DLL 99c2d6a43cf1d8972c75f2c92b7b831bcbd95283a23cf98926ab5b1a14d0e764.
// SmallQuotient alone produced e1d1a8411168c0ec52d0f358e4d99acefa663c7d89b9901c019741c60328e483.
assert.equal(civil.api.assemblySha256,"a5778f182e0bc06f2c01196c1686c68f8e5779576d76d6f11e90474918c1a817");
assert.deepEqual(civil.api.leaves,Array(4).fill("long"));
assert.equal(civil.api.output,"long");
assert(civil.wasm.length<748,"expected a smaller Civil module than .36");
verify(civil,fixtures("civil"));

// In the mask-only chains the only local.get, i64.eqz, if sequences
// test readiness. Count decoded instructions, skipping even 10-byte LEBs.
function readyTests(bytes) {
    let p = 8;
    function leb(skip=false) {
        let n = 0;
        for (let shift=0; shift<70; shift+=7) {
            const b = bytes.readUInt8(p++);
            if (!skip) n += (b&127)*2**shift;
            if (!(b&128)) return n;
        }
        assert.fail("unterminated immediate");
    }
    while (bytes.readUInt8(p++)!==10) {
        const size = leb();
        p += size;
    }
    const size = leb();
    assert.equal(p+size,bytes.length);
    assert.equal(leb(),1);
    const length = leb();
    assert.equal(p+length,bytes.length);
    for (let groups=leb(); groups>0; groups--) {
        leb();
        assert.equal(bytes[p++],0x7e);
    }
    let a, b, count = 0;
    while (p<bytes.length) {
        const op = bytes[p++];
        if ([0x20,0x21,0x22,0x41,0x42].includes(op)) leb(true);
        else if (op===0x04) {
            assert.equal(bytes[p++],0x40);
            if (a===0x20 && b===0x50) count++;
        } else assert([0x05,0x0b,0x0f,0x45,0x50,0x51,0x52,0x53,0x55,0x57,0x59,
            0x7c,0x83,0xa7,0xac].includes(op),"unexpected opcode "+op.toString(16));
        a = b;
        b = op;
    }
    return count;
}

function probe(name,source,rows,count) {
    const src = file(name+".gv");
    fs.writeFileSync(src,source);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    const artifact = build(name,src);
    if (count!==undefined) assert.equal(readyTests(artifact.wasm),count,name+" readiness");
    verify(artifact,rows);
}

const min = -2147483648, max = 2147483647;
const inputs = [min,-8,-6,-5,-4,-1,0,1,2,3,4,7,12,max];
const rows = f => [...inputs.map(n=>[n,...f(n)]),[min-1,5,0],[max+1,5,0],[0,...f(0)]];

// Only the first two sites are mutually exclusive. Both can feed the third.
// Moving the second endpoint by one creates overlap at exactly -5.
for (const overlap of [false,true]) {
    const limit = overlap ? -6 : -5;
    probe(overlap ? "Overlap" : "Disjoint",`int main(int n) {
        var x = n & 15;
        var a = if(n != -5){19}else{x};
        var b = if(n <= ${limit}){23}else{x};
        var c = if(n >= -5){x}else{29};
        return a+b+c;
    }`,rows(n=>{
        const x = n&15;
        return [0,(n===-5 ? x : 19)+(n>limit ? x : 23)+(n>=-5 ? x : 29)];
    }),overlap ? 2 : 1);
}

const lo = -(1n<<63n), hi = -lo-1n;
probe("Limits",`long main(long n) {
    var x = n & 15L;
    var a = if(n == (-9223372036854775807L-1L)){x}else{19L};
    var b = if(n >= 9223372036854775807L){x}else{23L};
    var c = if(n < 0L){x}else{29L};
    return a+b+c;
}`,[lo,lo+1n,-1n,0n,hi-1n,hi].map(n=>{
    const x = n&15n;
    return [n,0,(n===lo ? x : 19n)+(n===hi ? x : 23n)+(n<0n ? x : 29n)];
}),1);

// The first two sites skip a zero divisor. Only the third can demand it.
// A failed earlier contract takes precedence over that demand.
probe("Faults",`record Input { int n; int gate; }
int main(Input p) {
    var x = 60 / p.n;
    var a = if(p.n == -5){x}else{19};
    var b = if(p.n > 2){x}else{23};
    var c = if(p.gate != 0){x}else{29};
    return Require(p.gate >= 0,a+b+c);
}`,inputs.flatMap(n=>[-1,0,1,2].map(gate=>{
    if (gate<0) return [n,gate,4,0];
    if (gate!==0 && n===0) return [n,gate,2,0];
    const x = n===0 ? 0 : Math.trunc(60/n);
    return [n,gate,0,(n===-5 ? x : 19)+(n>2 ? x : 23)+(gate!==0 ? x : 29)];
})));
