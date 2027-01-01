// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// With Release Library and NumericHost built, from the checkout root:
// node Experiments/NumericWasmChecks/zero-comparison.cjs NEW_DIRECTORY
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

// SHA-256 of the plan, current DLL and restored .37 Wasm concatenated in that order.
const pins = {
    // With the pre-SmallQuotient DLL the Civil digest was
    // 64b543545524d4bc90f4aefb1666637ea1ff7d20ecb18b696b43be00c369bd58.
    // SmallQuotient alone produced bfd94d0a1f72b1149b9473e338286609df226cb891235fc06036e9d0b8db5ed0.
    civil:"60c4f6024f5ca87d8d44c419f62e07fc6bc8bc6bb86c3236b26afabf375e2f96",
    Zero:"12aa1e32f53493c86d9b56b4d54bfc1442babb4dd595a30b383474485e2e67ac",
    Join:"1e47defabc2fd0c7ce7dc5a1cfaf4da62e2592f1c0a29cfe1e2f281555307fd9",
    Nonzero:"85c630427a8591c0f1e6ea83066e0a43b0a2253cd9c40b3198bececc079e59f3",
    Dynamic:"ac9480e9641babbf2ceebe2671a15485e37d1b687bbc189ec11328ea18f7be9c"
};

function leb(n) {
    return n<128 ? [n] : [(n&127)|128,...leb(n>>>7)];
}

// Only undo tee L, eqz, extend at decoded instruction boundaries.
// Leave the subsequent tee L2, wrap, if (comparison reused later) intact.
function restore(bytes,name,sites) {
    if (!sites) return bytes;
    let p = 8;
    function read() {
        let n = 0;
        for (let shift=0; shift<35; shift+=7) {
            const b = bytes.readUInt8(p++);
            n += (b&127)*2**shift;
            if (!(b&128)) return n;
        }
        assert.fail("bad length");
    }
    while (bytes.readUInt8(p++)!==10) {
        const size = read();
        p += size;
    }
    const header = bytes.subarray(0,p);
    const size = read();
    assert.equal(p+size,bytes.length);
    assert.equal(read(),1);
    const length = read();
    let last = p;
    assert.equal(p+length,bytes.length);
    for (let groups=read(); groups>0; groups--) {
        read();
        assert.equal(bytes[p++],0x7e);
    }
    const ops = [];
    while (p<bytes.length) {
        const start = p, op = bytes[p++];
        let arg;
        if ([0x20,0x21,0x22,0x0d].includes(op)) arg = read();
        else if (op===0x41 || op===0x42) {
            while (bytes.readUInt8(p++)&128) {} // signed constant
        } else if (op===3 || op===4) assert.equal(bytes[p++],0x40);
        else assert([5,11,15,0x45,0x50,0x51,0x52,0x53,0x55,0x56,0x57,0x58,0x59,
            0x7c,0x7d,0x7e,0x7f,0x81,0x83,0x84,0x85,0x87,0xa7,0xac].includes(op),
            "unrecognized opcode "+op.toString(16));
        ops.push({start,op,arg});
    }
    const chunks = [];
    let count = 0;
    for (const [i,{start,op,arg}] of ops.entries()) {
        if (op!==0x22 || ops[i+1].op!==0x50) continue;
        assert.equal(ops[i+2].op,0xac);
        if (name==="Zero") {
            assert.equal(ops[i+3].op,0x22);
            for (const local of [arg,ops[i+3].arg])
                assert(ops.slice(i+4).some(x=>x.op===0x20 && x.arg===local),"missing later read");
        }
        chunks.push(bytes.subarray(last,start),Buffer.from([0x21,...leb(arg),0x20,...leb(arg),0x42,0,0x51]));
        last = ops[i+2].start;
        count++;
    }
    assert.equal(count,sites);
    const body = Buffer.concat([...chunks,bytes.subarray(last)]);
    const code = Buffer.concat([Buffer.from([1,...leb(body.length)]),body]);
    const original = Buffer.concat([header,Buffer.from(leb(code.length)),code]);
    console.log(name,"bytes",original.length,"->",bytes.length,
        "instructions",ops.length+2*sites,"->",ops.length);
    return original;
}

function check(name,source,sites,rows) {
    const plan = file(name+".json"), dir = file(name);
    const bytes = cli("project-plan",source);
    fs.writeFileSync(plan,bytes);
    cli("compile-plan","--target","cil,wasm",plan,dir);
    const read = f => fs.readFileSync(path.join(dir,f));
    const wasm = read("GiveNumeric.wasm"), dll = read("GiveNumeric.dll"), api = JSON.parse(read("api.json"));
    assert.deepEqual([api.planSha256,api.assemblySha256,api.wasmSha256],[hash(bytes),hash(dll),hash(wasm)]);
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const original = restore(wasm,name,sites);
    assert.equal(hash(Buffer.concat([bytes,dll,original])),pins[name],name+" with restored .37 Wasm");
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
    assert([...api.leaves,api.output].every(t=>t==="long"));
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "'+"0".repeat(arity+1)+'"; }\n');
    execFileSync("dotnet",["build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app]);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,rows.length,"rows checked, JIT and standalone Wasm");
}

check("civil","Benchmarks/Matched/Give/civil.gv.json",6,[
    [1900,2,29,0,4,0],[1900,3,1,0,0,998861760],[2000,2,29,0,0,1051456320],
    [2023,2,29,0,4,0],[2024,2,29,17,0,1064079377],[2400,12,31,1,0,1262276641]
]);

// Dynamic remainder has distinct stores in the divisor -1 and ordinary
// arms. The join intervenes before the load so it must preserve its image.
function probe(name,test,join=false) {
    const src = file(name+".gv");
    fs.writeFileSync(src,`record Row { long n; long divisor; long goal; }
long main(Row q) {
    var r = q.n % ${join ? "q.divisor" : "9223372036854775807L"};
    var match = r == ${test};
    var first = if (match) { 7L } else { 11L };
    var last = if (match) { 13L } else { 17L };
    return first + last + r${join ? "" : " + (12L / q.divisor)"};
}`);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    const high = 1n<<32n, min = -(1n<<63n), max = -min-1n;
    const cases = [[high,3n,high],[-high,7n,0n],[min,-1n,-1n],[max,1n,0n],[128n,5n,128n],
        [0n,0n,0n],[0n,2n,1n],[max-1n,0n,0n],[max-2n,max,0n],[1n,1n,0n]];
    check(name,src,name==="Zero" ? 1 : 0,cases.map(row=>{
        const [n,d,goal] = row;
        if (join && !d) return [...row,2,0];
        const r = n % (join ? d : max);
        const value = r + (r===(test==="q.goal" ? goal : BigInt(test.slice(0,-1))) ? 20n : 28n);
        if (value>max) return [...row,1,0];
        if (!d) return [...row,2,0];
        return [...row,0,join ? value : value+12n/d];
    }));
}

probe("Zero","0L");
probe("Join","0L",true);
probe("Dynamic","q.goal");
probe("Nonzero","128L");
