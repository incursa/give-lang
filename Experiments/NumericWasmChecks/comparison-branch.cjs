// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// With Release Library and NumericHost built, from the checkout root:
// node Experiments/NumericWasmChecks/comparison-branch.cjs NEW_DIRECTORY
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
const examples = "Experiments/NumericHost/examples/";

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
    assert([...api.leaves,api.output].every(t=>["long","int","bool"].includes(t)));
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "'+"0".repeat(arity+1)+'"; }\n');
    execFileSync("dotnet",["build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app]);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,rows.length,"rows checked, JIT and standalone Wasm");
}

// Re-expand to the Wasm before branch fusion on .36 with exclusive demand and literal truth.
// Each pair pins the concatenated hex plan and DLL digests, then the old Wasm.
const pins = {
    // Before SmallQuotient the Civil plan + DLL digest was
    // 097a473584cfe4aaf6a95c77a10d13f17b9e837e9376fc13753758f1b1036313.
    // SmallQuotient alone produced 6d7547f1175f420f2facd118b6202dab045b586d3a15f2b6f2b04398bd18c90c.
    civil: ["400448eb57904a77e76a633d8f87d1368a0532adfa897434196ff531fd733122",
            "c8d199fb93641860598c39ca9c5b890fb5f363eef7db76f895b15b730101e44d"],
    Dispatch: ["d4c18fd97244da0f4e6f6e57b1010dd26b68ee5abff6e59f3aa94a5076ff1e62",
               "34094b764c171484ede841a821493219fba33f77a553eb9e09c2a3de2a8f27b0"],
    Restock: ["b5d89fc12d87a460f5402643d6bd710f5f09388463842e46e733e107e9c75471",
              "be36bb5908ae4927b496dd67970bb6ab512f9642ab00ce25fcb72c4a56f8f112"],
    Quote: ["12f2097c727432064ff54a31e3369aa5141803b85089dc36cb9efb7b8c824d7d",
            "bd4311b79a3d0de117bb778dc1c36fa4df937f2b8ad9e9c2be06d63ae9d38fdf"],
    Wide: ["4fb80f240538bf6507f7222152c810b6668a5e85ae0d534132c41a820b05c5f7",
           "0bf7b2d301fc3d9276a2a2fe1f174d81f166220c7576a6c1506ff01b0b38a922"],
};

function leb(n) {
    return n<128 ? [n] : [(n&127)|128,...leb(n>>>7)];
}

// Decode the single function at instruction boundaries. Restore only
// compare, extend, tee, wrap, if to its former store/reload and truth tests.
function restore(bytes,name,sites) {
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
    let count = 0, zeros = 0;
    for (const [i,{start,op,arg}] of ops.entries()) {
        if (op!==0x22) continue;
        // Undo the later value/zero fold before comparing the original image.
        if (ops[i+1].op===0x50) {
            assert.equal(ops[i+2].op,0xac);
            chunks.push(bytes.subarray(last,start),Buffer.from([0x21,...leb(arg),0x20,...leb(arg),0x42,0,0x51]));
            last = ops[i+2].start;
            zeros++;
            continue;
        }
        assert([0x50,0x51,0x53,0x55,0x57,0x58,0x59].includes(ops[i-2].op));
        assert.equal(ops[i-1].op,0xac);
        assert.equal(ops[i+1].op,0xa7);
        assert.equal(ops[i+2].op,4);
        if (name==="Wide") {
            assert(arg>=128);
            assert(ops.slice(i+3).some(x=>x.op===0x20 && x.arg===arg),"missing later read");
        }
        chunks.push(bytes.subarray(last,start),Buffer.from([0x21,...leb(arg),0x20,...leb(arg),0x50,0x45]));
        last = ops[i+2].start;
        count++;
    }
    assert.equal(zeros,name==="civil" ? 6 : 0);
    assert.equal(count,sites);
    if (!sites) return bytes;
    const body = Buffer.concat([...chunks,bytes.subarray(last)]);
    const code = Buffer.concat([Buffer.from([1,...leb(body.length)]),body]);
    const original = Buffer.concat([header,Buffer.from(leb(code.length)),code]);
    console.log(name,"bytes",original.length,"->",bytes.length,
        "instructions",ops.length+2*(sites+zeros),"->",ops.length);
    return original;
}

function check(name,source,sites,rows) {
    const artifact = build(name,source);
    const {api,wasm} = artifact;
    const old = restore(wasm,name,sites);
    assert.equal(hash(api.planSha256+api.assemblySha256),pins[name][0],name+" plan and CIL");
    assert.equal(hash(old),pins[name][1],name+" original Wasm");
    verify(artifact,rows);
}

const min = -2147483648, max = 2147483647;
const hi = (1n<<63n)-1n, lo = -hi-1n, high = 1n<<32n;
check("civil","Benchmarks/Matched/Give/civil.gv.json",5,[
    [1,1,1,0,0,0],[9999,12,31,1439,0,5258964959],[1900,2,29,0,4,0],
    [1900,3,1,0,0,998861760],[2000,2,29,0,0,1051456320],[2024,4,31,0,4,0],
    [lo,hi,1,-1,4,0],[2024,2,29,17,0,1064079377],[2023,2,28,1440,4,0],
    [2023,2,28,1439,0,1063553759]
]);

// A noncanonical bool whose low word is zero must still fail before use.
// Disabled and zero-visit paths skip the division. Reuse after each fault.
check("Dispatch",examples+"Dispatch.gv.json",1,[
    [1,high,42,0,1,5,0],[4,1,342,9,1,0,152],[1,1,1,0,-1,4,0],
    [max,0,30,0,1,0,0],[1,1,1,0,1,2,0],[0,1,30,0,1,0,0],
    [2,1,hi,1,1,1,0],[1,1,lo,1,1,0,lo],[1,1,lo,-1,1,1,0],[2,1,-19,4,1,0,-8]
]);
check("Restock",examples+"Restock.gv.json",1,[
    [6,4,1,10,3,1,0,130],[2,-1,0,10,0,0,4,0],[1,-1,0,17,0,0,0,17],
    [2,-1,0,10,0,1,2,0],[max,0,-1,3,0,0,0,3],[2,-1,-1,max,4,1,1,0],
    [0,-1,-1,10,0,lo,5,0],[3,-1,-1,0,4,1,0,90]
]);
check("Quote",examples+"Quote.gv.json",0,[
    [high,100,1,0,5,0],[0,max,0,64,0,-1],[1,max,0,64,1,0],[1,100,0,64,2,0],
    [1,100,1,64,3,0],[1,-1,0,-1,4,0],[1,100,-2,1,0,-26],[1,100,1,0,0,105]
]);

// A shared comparison in a multi-byte local must survive the first branch.
function wide() {
    const cells = Array.from({length:66},(_,i)=>"v"+(i+1));
    return `record Pair { int y; long x; }
int main(Pair q) {
    var y = q.y;
    ${cells.map((s,i)=>"var "+s+" = y + "+(i+1)+";").join("\n    ")}
    var a = ${cells.slice(0,33).join("+")};
    var sum = a+${cells.slice(33).join("+")};
    var flag = q.x < 0L;
    var first = if(flag){7}else{11};
    var last = if(flag){13}else{17};
    return sum+first+last;
}`;
}
fs.writeFileSync(file("Wide.gv"),wide());
fs.writeFileSync(file("Wide.gv.json"),JSON.stringify({schema:"give.project.v3",source:"Wide.gv"}));
check("Wide",file("Wide.gv.json"),1,[
    [0,lo,0,2231],[0,hi,0,2239],[max,0,1,0],[0,-high,0,2231],
    [min,lo,1,0],[0,high,0,2239],[max+1,0,5,0],[-33,-1,0,53]
]);
