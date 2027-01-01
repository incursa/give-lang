// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Run from the checkout root: node Experiments/NumericWasmChecks/frozen.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {spawnSync,execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/frozen.js");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const read = (dir,name) => fs.readFileSync(path.join(dir,name));
const hash = data => createHash("sha256").update(data).digest("hex");
const page = 65536, MiB = 1<<20;
const sample = "examples/tables/Lookup.gv";
const lookupPin = "79cdb6a2463cab83fea57fa66b3c9a943abe9a39bd584eafe0ec161f88567c07";
const largePin = "ec9fd65ee093452d02bfd1601ea2e4f27580eda4e1ac0368b940815b5ea68ace";

// Exercise the checkout launcher for deployment. Use its CLI directly for
// repeated invocations so refusal tests can also inspect stdout and stderr.
function cli(args,{input="",error,launcher=false} = {}) {
    const exe = launcher ? ["./give"] : ["dotnet","Experiments/Library/bin/Release/net10.0/Monad.Library.dll"];
    const p = spawnSync(exe[0],[...exe.slice(1),...args],{encoding:"utf8",input});
    if (p.error) throw p.error;
    assert.equal(p.status,error ? 1 : 0,args.join(" ") + "\n" + p.stderr);
    if (error) {
        assert.equal(p.stdout,"");
        assert.match(p.stderr,error);
        assert(!fs.existsSync(args.at(-1)),"Published a refused build");
    } else assert.equal(p.stderr,"");
    return p.stdout.trim();
}

function source(name,code) {
    const filename = file(name+".gv");
    fs.writeFileSync(filename,code);
    return filename;
}

// The unchanged v1 and v2 identities and an inline byte table are pinned
// independently of any digest supplied by the new deployment command.
function legacy() {
    for (const [name,body,version,pin] of [
        ["long","public long main(long n) { return n; }",1,
            "768f52f0a0753b92863579c956c74a3248d880c968f4c11c1661cd171ce963f2"],
        ["ushort","public ushort main(ushort n) { return n; }",2,
            "5f227897f2ca10d050ac64500688c6cfde8c1a640b5f52bceff7f14f397b827f"],
        ["inline",'private const bytes Table = Unhex("0080ff31"); public int main(int n) { return Table[n]; }',1,
            "7038a4d0e905ca2a17af91c5ef8767a915207590bb8d6f0607c68d1365e9ee83"]
    ]) {
        const src = source(name,"namespace Identity; "+body);
        fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(src)}));
        cli(["compile","--target","cil,wasm",src,file(name)],{launcher:true});
        const api = JSON.parse(read(file(name),"api.json"));
        assert.equal(api.schema,"give.numeric.v"+version);
        assert.equal(api.wasmSha256,pin);
        assert.equal(hash(read(file(name),"GiveNumeric.wasm")),pin);
    }
    console.log("PASS legacy numeric v1, v2 and inline table Wasm pins");
}

// Decode the public binary, including multi-byte section lengths and page
// counts. One active data segment must contain exactly the expected cells.
function audit(wasm,cells) {
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    let pos = 8;
    function leb() {
        let n = 0;
        for (let shift=0; shift<35; shift+=7) {
            const b = wasm[pos++];
            n += (b & 127) * 2**shift;
            if (!(b & 128)) return n;
        }
        assert.fail("Invalid unsigned LEB128");
    }
    for (const id of [1,3,5,7,10,11]) {
        assert.equal(wasm[pos++],id);
        const size = leb(), end = pos + size;
        assert(end <= wasm.length);
        if (id === 1) assert.deepEqual([...wasm.subarray(pos,end)],[1,0x60,1,0x7e,2,0x7f,0x7e]);
        if (id === 3) assert.deepEqual([...wasm.subarray(pos,end)],[1,0]);
        if (id === 5) {
            const pages = Math.ceil(cells.length/page);
            assert.deepEqual([leb(),leb(),leb(),leb()],[1,1,pages,pages]);
            assert.equal(pos,end);
        }
        if (id === 11) {
            assert.deepEqual([leb(),leb(),wasm[pos++],leb(),wasm[pos++]],[1,0,0x41,0,0x0b]);
            assert.equal(leb(),cells.length);
            assert.equal(end-pos,cells.length);
            assert(wasm.subarray(pos,end).equals(cells),"Unexpected active data");
        }
        pos=end;
    }
    assert.equal(pos,wasm.length);
    const first = new WebAssembly.Instance(mod).exports.run;
    wasm.fill(0);
    const second = new WebAssembly.Instance(mod).exports.run;
    return [first,second,first];
}

const errors = {3:"Bounds",4:"Contract",5:"InvalidValue"};
async function exercise(name,dir,pin,cells,cases,bindings=1) {
    const plan = read(dir,"reader.json"), frame = read(dir,"table.gtb");
    const tablePin = read(dir,"table.sha256").toString();
    assert.equal(frame.readInt32LE(8),1);
    assert.equal(frame.readInt32LE(12),bindings);
    assert.equal(frame.length,16+40+112*bindings+cells.length);
    assert(frame.subarray(-cells.length).equals(cells));
    const js = await Promise.all([false,true].map(proof=>GiveFrozen.bind(plan,{frame,tablePin},pin,{proof})));
    const input = cases.map(([n])=>JSON.stringify([String(n)])).join("\n")+"\n";
    const replies = cli(["frozen",dir,pin,"--checked"],{input});
    assert.equal(cli(["frozen",dir,pin],{input}),replies);
    const checked = replies.split("\n").map(JSON.parse);
    assert.equal(checked.length,cases.length);
    const dest = file(name+"-numeric");
    cli(["build-frozen",dir,pin,dest],{launcher:true});
    assert.deepEqual(fs.readdirSync(dest).sort(),["GiveNumeric.dll","GiveNumeric.wasm","api.json"]);
    const api = JSON.parse(read(dest,"api.json")), wasm = read(dest,"GiveNumeric.wasm");
    const dll = read(dest,"GiveNumeric.dll");
    assert.deepEqual(api,{
        schema:"give.numeric.v1",assembly:"GiveNumeric",type:"Give.Generated.Numeric",method:"Run",
        wasmExport:"run",input:"int",leaves:["int"],output:"int",
        planSha256:hash(plan),readerSha256:pin,tableSha256:tablePin,
        assemblySha256:hash(dll),wasmSha256:hash(wasm)
    });
    const report = JSON.parse(cli(["explain-frozen",dir,pin]));
    assert.deepEqual(report.api,api);
    assert.equal(report.wasmBytes,wasm.length);
    assert.equal(report.assemblyBytes,dll.length);

    const pub = file(name+"-published");
    cli(["publish-frozen",dir,pin,"wasm",pub],{launcher:true});
    assert.deepEqual(fs.readdirSync(pub).sort(),["GiveNumeric.wasm","api.json","run.cjs"]);
    assert.deepEqual(JSON.parse(read(pub,"api.json")),api);
    assert(read(pub,"GiveNumeric.wasm").equals(wasm));
    const csv = cases.map(([n])=>n).join("\n")+"\n";
    const answers = cases.map(([,status,value])=>status+","+value).join("\n")+"\n";
    assert.equal(execFileSync(process.execPath,[path.join(pub,"run.cjs")],{input:csv,encoding:"utf8"}),answers);
    const runs = audit(wasm,cells);
    frame.fill(0);
    plan.fill(0);
    for (const [i,[n,status,value]] of cases.entries()) {
        const where = name+"("+n+")";
        assert.deepEqual(checked[i],status ? {ok:false,error:errors[status]} : {ok:true,value:String(value)},where);
        for (const run of runs) assert.deepEqual(run(BigInt(n)),[status,BigInt(value)],where);
        for (const run of js) {
            if (status) assert.throws(()=>run([BigInt(n)]),{code:BigInt(status)},where);
            else assert.equal(run([BigInt(n)]),BigInt(value),where);
        }
    }
    console.log("PASS",name,cases.length,"rows, CLI and JS both modes, private Wasm, explain and publish");
}

function pages(n) {
    const data = Buffer.alloc(n*page), cases = [];
    for (let i=0; i<n; i++) {
        data.fill(i,i*page,(i+1)*page);
        cases.push([i*page,0,i],[(i+1)*page-1,0,i]);
    }
    for (const index of [-2147483648,-1,n*page,2147483647]) cases.push([index,3,0]);
    cases.push([0,0,0]);
    return [data,cases];
}

async function main() {
    const lookup = file("lookup"), large = file("large"), bad = file("rejected");
    assert.equal(cli(["freeze",sample,lookup],{launcher:true}),lookupPin);
    await exercise("lookup",lookup,lookupPin,...pages(64));
    const big = source("Large",fs.readFileSync(sample,"utf8").replace("FreezePages(64,","FreezePages(256,"));
    const options = ["freeze","--const-bytes",String(128*MiB),"--const-output"];
    cli([...options,String(16*MiB+3),big,bad],{error:/--const-output/});
    assert.equal(cli([...options,String(16*MiB+4),big,large]),largePin);
    assert.deepEqual(read(lookup,"reader.json"),read(large,"reader.json"));
    await exercise("large",large,largePin,...pages(256));

    // Same reader, different table. Neither its old approval nor a digest
    // copied out of the deployment authorizes this new reader/table pair.
    for (const wrong of [lookupPin,"0".repeat(64),read(large,"table.sha256").toString()])
        cli(["build-frozen",large,wrong,bad],{error:/Unapproved/});

    cli(["publish-frozen",large,lookupPin,"wasm",bad],{launcher:true,error:/Unapproved/});

    const alias = file("alias");
    const src = source("Alias",`namespace Alias;
private const FrozenBytes A = FreezePages(257, Page);
private const FrozenBytes B = FreezePages(257, Twin);
private bytes Page(int i) { return Byte((37 * i + 11) % 256); }
private bytes Twin(int i) { return Page(i); }
public int main(int n) {
    var bad = A[999];
    if (n == -1) { return bad; }
    if (n == -2) { return ByteAt(B, 999); }
    if (n == -3) { return ByteAt(Require(n >= 0, A), 0); }
    if (n == -4) { return 777; }
    if (n == -5) { return B[^1]; }
    return A[n] + ByteAt(B, n);
}
`);
    const approved = cli(["freeze",src,alias]);
    const cells = Buffer.alloc(257);
    const cases = [[-1,3,0],[-2,5,0],[-3,4,0],[-4,0,777],[-5,0,11],[-2147483648,3,0]];
    for (let i=0, v=11; i<cells.length; i++, v=(v+37)&255) {
        cells[i]=v;
        cases.push([i,0,2*v]);
    }
    cases.push([257,3,0],[2147483647,3,0],[0,0,22]);
    await exercise("alias",alias,approved,cells,cases,2);
    const corrupt = file("corrupt");
    fs.cpSync(alias,corrupt,{recursive:true});
    const changed = read(corrupt,"table.gtb");
    changed[changed.length-1]^=1;
    fs.writeFileSync(path.join(corrupt,"table.gtb"),changed);
    cli(["build-frozen",corrupt,approved,bad],{error:/digest/});
    fs.writeFileSync(path.join(corrupt,"table.gtb"),read(alias,"table.gtb"));
    fs.appendFileSync(path.join(corrupt,"reader.json"),"\n");
    cli(["build-frozen",corrupt,approved,bad],{error:/canonical/});
    console.log("PASS quota, stale or bogus approval, corrupt payload and noncanonical reader refusals");
    // Same root byte loop and captured alias as FrozenTableChecks/build.py.
    const scan = file("scan");
    const walk = source("Scan",`namespace Values;
private const FrozenBytes Codes=FreezePages(4, Page);
private const FrozenBytes Alias=FreezePages(4, Page);
private bytes Page(int n){return Byte(n);}
public int main(int stop){
  var total=0;
  foreach(var x in Codes) {
    if(x==stop){break;}
    if(x==1){continue;}
    total=total+Alias[x];
  }
  return total;
}
`);
    const scanPin = cli(["freeze","--const-iterations","4","--const-output","12",walk,scan]);
    await exercise("scan",scan,scanPin,Buffer.from([0,1,2,3]),[
        [-2147483648,0,5],[-1,0,5],[0,0,0],[1,0,0],[2,0,0],[3,0,2],[4,0,5],[2147483647,0,5],[0,0,0]
    ],2);
    legacy();
}
main().catch(e=>{console.error(e);process.exitCode=1;});
