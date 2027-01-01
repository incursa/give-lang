// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/constant-row.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name=>path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Give.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const cli = (...args)=>execFileSync("dotnet",[compiler,...args],{maxBuffer:8<<20});
const hash = data=>createHash("sha256").update(data).digest("hex");
const min = -2147483648, max = 2147483647;
const inputs = [min-1,min,-3,-1,0,1,2,3,12,13,255,256,max,max+1,1];
const input = inputs.join("\n")+"\n";
const ok = value=>[0,BigInt.asIntN(64,BigInt(value))];
const fault = code=>[code,0n];

// Bind the actual CLR kernel and report just the method's IL length.
// Keep assembly padding and initialized data out of the instruction count.
const probe = file("probe");
fs.mkdirSync(probe);
fs.writeFileSync(path.join(probe,"Reader.csproj"),`<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
</Project>`);
fs.writeFileSync(path.join(probe,"Program.cs"),`using System;
using System.Reflection;
var method = Assembly.LoadFile(args[0]).GetType("Give.Generated.Numeric").GetMethod("Run");
Console.WriteLine(method.GetMethodBody().GetILAsByteArray().Length);
var run = method.CreateDelegate<Kernel>();
while (Console.ReadLine() is string text) {
    int status = run([long.Parse(text)], out long payload);
    Console.WriteLine($"{status},{payload}");
}
delegate int Kernel(long[] cells, out long value);
`);
execFileSync("dotnet",["build",probe,"-c","Release","-m:2","-nr:false","-v:q",
    "-p:NuGetAudit=false","-o",file("jit")]);

function compile(name,body,port="byte",left="255",right="128") {
    const src = file(name+".gv");
    fs.writeFileSync(src,`namespace Rows;
private const ${port}[] Base=Append(Append(${port}[](),${left}),${right});
public ${port} main(int n){${body}}`);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(src)}));
    const bytes = cli("project-plan",src);
    assert.equal(JSON.parse(bytes).schema,"give.scalar.v17");
    return bytes;
}

// Count real loads in the single run function, skipping instructions'
// immediates. A matching byte in the literal segment is not a load.
function inspect(wasm) {
    let p=8;
    function leb() {
        let n=0;
        for (let shift=0;shift<70;shift+=7) {
            const byte=wasm.readUInt8(p++);
            n+=(byte&127)*2**shift;
            if (!(byte&128)) return n;
        }
        assert.fail("Unterminated LEB");
    }
    while (wasm.readUInt8(p++)!==10) {
        const size=leb();
        p+=size;
    }
    const size=leb(), end=p+size;
    assert.equal(leb(),1);
    const body=leb();
    assert.equal(p+body,end);
    for (let groups=leb();groups>0;groups--) {
        leb();
        assert.equal(wasm[p++],0x7e);
    }
    const start=p;
    let loads=0;
    while (p<end) {
        const op=wasm[p++];
        if (op===0x31) { loads++; leb(); leb(); }
        else if ([0x20,0x21,0x22,0x41,0x42,0x0d].includes(op)) leb();
        else if (op===0x03 || op===0x04) assert.equal(wasm[p++],0x40);
        else assert([0x05,0x0b,0x0f,0x45,0x50,0xa7,0xac].includes(op) ||
            (op>=0x51 && op<=0x5a) || (op>=0x7c && op<=0x88),"Unexpected opcode "+op);
    }
    assert.equal(p,end);
    return {code:end-start,loads};
}

// Pin the Give plans and phase30 binaries for unedited reads and a dynamic read index.
// Compare the entire plan, CLR image and Wasm module for these controls.
const pins = {
    Static:["dfd3324649d6f0fe37bd11da6d3a3035348da5e9a6ee980f67824642b902edd5",
        "dc809f365dcf55bb2ebc9787aabebff309b84c4b43d9342a11b5f6401bcfbef1",
        "e02edadc63877682ec2b451b25a97fd9fb017ff6e207b8a1266b54473e7708ea"],
    Literal:["0e241a316120c7a82f3261b1cc6143b80a5636c7d9d13399536c93738b70d432",
        "4c1e522f1c4cf30910b5bf2485057579adb9e2f06def5393e9ea04da627910ab",
        "273cdb3ef9cca0f05ee09684b8dd66459186f589ab86b7ecf93266a7f5b75475"],
    DynamicRead:["e60f0b88cdc11509edee421503ccd3097132c3ab7773462648966561d80393db",
        "67b8c09fb5d3f378167950678e92d46cb2e912350e1eabf72044f25ab235bf61",
        "92f5038e3d6ba42f7656fd6130abeaaaa345445ed4eebca0624b5cf20e88c962"]
};

// Only these straight-line byte edits must shrink relative to phase30.
// Other observers can still need a runtime choice, a fault or a load.
const baseline = {Fixed:[172,77],Guarded:[345,171],Append:[169,74]};

function check(name,bytes,oracle,port="byte") {
    const kernel=file(name), plan=file(name+".json");
    fs.writeFileSync(plan,bytes);
    cli("compile-plan","--target","cil,wasm",plan,kernel);
    const dll=path.join(kernel,"GiveNumeric.dll"), wasm=fs.readFileSync(path.join(kernel,"GiveNumeric.wasm"));
    const api=JSON.parse(fs.readFileSync(path.join(kernel,"api.json")));
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,port);
    assert.equal(api.schema,["bool","int","long"].includes(port) ? "give.numeric.v1" : "give.numeric.v2");
    const hashes=[hash(bytes),hash(fs.readFileSync(dll)),hash(wasm)];
    assert.deepEqual([api.planSha256,api.assemblySha256,api.wasmSha256],hashes);
    if (pins[name]) assert.deepEqual(hashes,pins[name],name+" changed control");
    const mod=new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{kind:"function",name:"run"}]);
    const {run}=new WebAssembly.Instance(mod).exports;
    const expected=inputs.map(n=>n<min || n>max ? fault(5) : oracle(n));
    const batch=(...args)=>execFileSync("dotnet",args,{input,encoding:"utf8"}).trimEnd().split(/\r?\n/);
    const csv=expected.map(([s,v])=>s+","+v);
    assert.deepEqual(batch(host,plan),expected.map(([s,v])=>s+","+(port==="ulong" ? BigInt.asUintN(64,v) : v)),name+" checked");
    const results=batch(file("jit/Reader.dll"),dll);
    const il=Number(results.shift());
    assert.deepEqual(results,csv,name+" JIT");
    for (const [i,n] of inputs.entries()) assert.deepEqual(run(BigInt(n)),expected[i],name+" Wasm "+n);
    const {code,loads}=inspect(wasm);
    if (baseline[name]) {
        const [oldIL,oldWasm]=baseline[name];
        assert.equal(loads,0,name+" still reads the literal");
        assert(il<oldIL && code<oldWasm,name+" expected smaller bodies");
    }
    console.log("PASS",name,il,"IL bytes",code,"Wasm code bytes",loads,"loads",wasm.length,"module bytes");
}

const probeRow=(name,body,expected)=>check(name,compile(name,body),expected);
probeRow("Static","return Base[n];",n=>n===0 ? ok(255) : n===1 ? ok(128) : fault(3));
probeRow("Literal","return Base[1];",()=>ok(128));
probeRow("Fixed","var a=ReplaceAt(Base,0,49);return a[1];",()=>ok(128));
probeRow("Dynamic","var a=ReplaceAt(Base,n,49);return a[1];",
    n=>n===0 ? ok(128) : n===1 ? ok(49) : fault(3));
probeRow("DynamicRead","var a=ReplaceAt(Base,1,49);return a[n];",
    n=>n===0 ? ok(255) : n===1 ? ok(49) : fault(3));
probeRow("Join",`var a=if(n<0){ReplaceAt(Base,1,49)}else{Append(Base,73)};
    var b=ReplaceAt(a,0,99);return b[1];`,n=>ok(n<0 ? 49 : 128));
probeRow("Extension",`var a=if(n<0){ReplaceAt(Base,1,49)}else{Append(Base,73)};
    return a[2];`,n=>n<0 ? fault(3) : ok(73));

// The decided row still depends on successful completion of the edit.
// Index overflow precedes the value, then validation precedes bounds.
const ordered=compile("Order",`var a=ReplaceAt(Base,n+1-1,Require(12/n>0,(byte)49));
    return if(n==2){(byte)17}else{a[0]};`);
function order(n,invalid) {
    if (n===2) return ok(17);
    if (n===max) return fault(1);
    if (n===0) return fault(2);
    if (n<0 || n>12) return fault(4);
    if (invalid) return fault(5);
    return n===1 ? ok(255) : fault(3);
}
check("Order",ordered,n=>order(n,false));

function replaceTable(bytes,change) {
    const doc=JSON.parse(bytes);
    const tables=doc.body.exports[0].plan.steps.map(s=>s.activity).filter(a=>a.name==="Bytes");
    assert.equal(tables.length,1);
    const data=Buffer.from(tables[0].bytes,"base64");
    assert.equal(data.readUInt32LE(40),2);
    assert.deepEqual([...data.subarray(44)],[255,128]);
    tables[0].bytes=change(data).toString("base64");
    return Buffer.from(JSON.stringify(doc));
}
check("Malformed",replaceTable(ordered,b=>b.subarray(0,45)),n=>order(n,true));
const cap=compile("Cap",`var a=Append(Base,49);
    var b=if(n==0){a}else{Append(a,73)};
    var c=Append(b,99);return c[1];`);
check("Cap",replaceTable(cap,data=>{
    const bytes=Buffer.alloc((1<<20)-2);
    data.copy(bytes);
    bytes.writeUInt32LE(bytes.length-44,40);
    return bytes;
}),n=>n===0 ? ok(128) : fault(5));

// A fixed edit can make the original row known without making the
// producer total. A dormant replacement must not even inspect the base.
const fixed=compile("Guarded",`var a=ReplaceAt(Base,1,Require(12/n>0,(byte)49));
    return if(n==2){(byte)17}else{a[0]};`);
function guarded(n,invalid) {
    if (n===2) return ok(17);
    if (n===0) return fault(2);
    if (n<0 || n>12) return fault(4);
    return invalid ? fault(5) : ok(255);
}
check("Guarded",fixed,n=>guarded(n,false));
check("WrongType",replaceTable(fixed,b=>{b[8]^=1;return b;}),n=>guarded(n,true));

// The second fixed append is deliberately one cell past capacity. Even
// a read of row zero must observe the failed edit before returning data.
const full=compile("Full","var a=Append(Base,49);var b=Append(a,99);return b[0];");
check("Full",replaceTable(full,data=>{
    const bytes=Buffer.alloc((1<<20)-1);
    data.copy(bytes);
    bytes.writeUInt32LE(bytes.length-44,40);
    return bytes;
}),()=>fault(5));
probeRow("Append","var a=Append(Base,73);return a[1];",()=>ok(128));
probeRow("Overwritten","var a=ReplaceAt(Base,1,49);var b=Append(a,99);return b[1];",()=>ok(49));
probeRow("PastEnd","var a=Append(Base,73);return a[3];",()=>fault(3));

// Observe the original typed payload when a different row is replaced.
for (const [port,left,right,value] of [
    ["sbyte","0","-128",-128n],["short","1","-32768",-32768n],
    ["ushort","0","65535",65535n],["int","1","-2147483648",-2147483648n],
    ["uint","0U","4294967295U",4294967295n],
    ["long","1L","-9223372036854775808",-(1n<<63n)],
    ["ulong","0UL","18446744073709551615UL",(1n<<64n)-1n],
    ["char","'A'","'🦋'",0x1f98bn],["bool","false","true",1n],["bit","0","1",1n]
]) {
    const bytes=compile(port,`var a=ReplaceAt(Base,0,${left});return a[1];`,port,left,right);
    check(port,bytes,()=>ok(value),port);
}
