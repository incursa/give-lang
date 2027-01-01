// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/fixed-edits.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const cli = (...args) => execFileSync("dotnet",[compiler,...args]);
const hash = b => createHash("sha256").update(b).digest("hex");

function project(name,body) {
    const source = file(name+".gv");
    fs.writeFileSync(source,body);
    fs.writeFileSync(source+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(source)}));
    return source;
}

function plan(body,port="int") {
    const base = port==="char" ? "Append(Append(char[](),'A'),'Z')" : "Append(Append(int[](),3),5)";
    return `namespace Probe;
        private const ${port}[] Base=${base};
        public ${port} main(${port} n){${body}}`;
}

// Decode instructions, never search the data section or LEB operands for
// opcode bytes. Bounds tests, row matches and byte loads are distinct.
function inspect(wasm) {
    let p = 8;
    function leb() {
        let n = 0;
        for (let shift=0; shift<70; shift+=7) {
            const byte = wasm.readUInt8(p++);
            n += (byte & 127) * 2**shift;
            if (!(byte & 128)) return n;
        }
        assert.fail("unterminated immediate");
    }
    const ops = [], sections = [];
    while (p<wasm.length) {
        const id = wasm.readUInt8(p++), size = leb(), end = p+size;
        sections.push(id);
        if (id!==10) { p=end; continue; }
        assert.equal(leb(),1);
        const length = leb();
        assert.equal(p+length,end);
        for (let groups=leb(); groups>0; groups--) {
            leb();
            assert.equal(wasm[p++],0x7e);
        }
        while (p<end) {
            const op = wasm[p++];
            ops.push(op);
            if (op===0x31) { leb(); leb(); }
            else if ([0x20,0x21,0x22,0x41,0x42,0x0d].includes(op)) leb();
            else if (op===0x03 || op===0x04) assert.equal(wasm[p++],0x40);
            else assert([0x05,0x0b,0x0f,0x45,0x50,0x51,0x52,0x53,0x55,0x56,0x57,0x58,
                0x59,0x7c,0x7d,0x7e,0x7f,0x83,0x84,0x85,0x86,0xa7,0xac].includes(op),
                "unexpected opcode "+op.toString(16));
        }
        assert.equal(p,end);
    }
    const count = op => ops.filter(x=>x===op).length;
    assert.equal(sections.includes(5),count(0x31)>0,"unexpected memory");
    assert.equal(sections.includes(11),count(0x31)>0,"unexpected table data");
    return [count(0x58),count(0x51),count(0x31)];
}

function check(name,bytes,rows,shape,pin) {
    const pathName = file(name+".json"), dir = file(name);
    fs.writeFileSync(pathName,bytes);
    cli("compile-plan","--target","cil,wasm",pathName,dir);
    const wasm = fs.readFileSync(path.join(dir,"GiveNumeric.wasm"));
    const api = JSON.parse(fs.readFileSync(path.join(dir,"api.json")));
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.wasmSha256,hash(wasm));
    if (pin) assert.equal(hash(wasm),pin,name+" changed fallback image");
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    if (shape) assert.deepEqual(inspect(wasm),shape,name+" bounds, equality, byte loads");
    const {run} = new WebAssembly.Instance(mod).exports;
    const input = rows.map(([n])=>n+"\n").join("");
    const expected = rows.map(([,s,v=0])=>s+","+v+"\n").join("");
    assert.equal(execFileSync("dotnet",[host,pathName],{input,encoding:"utf8"}),expected,name);
    for (const [n,status,value=0] of rows)
        assert.deepEqual(run(BigInt(n)),[status,BigInt(value)],name+" "+n);
    console.log("PASS",name,rows.length,"rows",wasm.length,"bytes");
}

const min = -2147483648, max = 2147483647;
function probe(name,body,shape,expected,pin) {
    const bytes = cli("project-plan",project(name,plan(body)));
    const rows = [min,-1,0,1,2,max].map(n=>[n,...expected(n)]);
    check(name,bytes,[...rows,[min-1,5],[max+1,5],rows[3]],shape,pin);
}

probe("Set","var b=ReplaceAt(Base,1,n);return b[1];",[0,0,0],n=>[0,n]);
probe("Append","var b=Append(Base,n);return b[2];",[0,0,0],n=>[0,n]);
probe("Other","var b=ReplaceAt(Base,1,n);return b[0];",[0,0,0],()=>[0,3]);
probe("Chain","var a=Append(Base,n);var b=ReplaceAt(a,1,7);return b[2];",[0,0,0],n=>[0,n]);
probe("DynamicSet","var b=ReplaceAt(Base,n,7);return b[1];",[1,1,4],
    n=>n<0 || n>=2 ? [3] : [0,n===1 ? 7 : 5]);
probe("DynamicGet","var b=ReplaceAt(Base,1,n);return b[n];",[1,1,4],
    n=>n<0 || n>=2 ? [3] : [0,n===1 ? 1 : 3]);
probe("Join","var i=if(n<0){0}else{1};var b=ReplaceAt(Base,i,7);return b[1];",
    [1,1,4],n=>[0,n<0 ? 5 : 7]);

// A dormant edit must not divide. A demanded bad edit still divides
// before checking the row, even if the subsequent read misses the edit.
probe("Lazy","var b=ReplaceAt(Base,1,12/n);return if(n==0){33}else{b[1]};",
    [0,2,0],n=>[0,n===0 ? 33 : Math.trunc(12/n)]);
probe("Invalid","var b=ReplaceAt(Base,2,12/n);return b[0];",[0,1,0],n=>[n===0 ? 2 : 3]);
probe("Negative","var b=ReplaceAt(Base,-1,n);return b[0];",[0,0,0],()=>[3]);

// Pre-filter Wasm pins cover the whole function, including local IDs,
// dynamic comparisons, loop back-edge and terminal status/payload code.
probe("DynamicBoth","var b=ReplaceAt(Base,n,7);return b[n];",[2,1,4],
    n=>n<0 || n>=2 ? [3] : [0,7],"61a0e36dcb20dc788fb9d0d0cd43eba97011fb4091638dcb1865f41c13d70d94");
probe("Loop","var b=ReplaceAt(Base,1,n);var s=0;for(var i=0;i<2;i++){s=s+b[i];}return s;",
    [2,1,4],n=>n===max ? [1] : [0,3+n],"8c0918f84225e424648c2296edf13e79dec3aea9d76bd6c2e616d9e81bca4ef1");
probe("Static","return Base[n];",[1,0,4],n=>n<0 || n>=2 ? [3] : [0,n===0 ? 3 : 5],
    "d2bfb439f146b232cee142698df662aa53ec9b01faba9cbf6d45ac27cf9957a6");

// The remaining unsigned test excludes surrogate input, even when
// the edit itself cannot miss. No fallback memory is needed.
const character = project("Char",plan("var b=ReplaceAt(Base,1,n);return b[1];","char"));
check("Char",cli("project-plan",character),[
    [0,0,0],[0xd800,5],[0xdfff,5],[0x1f3b8,0,0x1f3b8],[0x10ffff,0,0x10ffff],[0x110000,5]
],[1,0,0]);

// Keep the historical long-to-long image from NumericHost/primitives.py.
const original = name => project(name,fs.readFileSync("examples/fastid/"+name+".gv"));
const ids = cli("pack","Incursa.Ids",original("Codec"));
fs.writeFileSync(file("ids.json"),ids);
check("Original",cli("link",file("ids.json"),hash(ids),original("Bits")),
    [[0,0,0],[-1,0,-1],[2,0,256],[256,0,2]],null,
    "ecd854460dfcc5ed4f7917d9626237bdaa97823b4195659663ebd5c13b265dba");
