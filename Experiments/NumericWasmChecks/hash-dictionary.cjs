// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/hash-dictionary.cjs NEW_DIRECTORY
// The companion frozen-dictionary.cjs owns the dense and unindexed controls.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const hash = b=>createHash("sha256").update(b).digest("hex");
function invoke(args,input="") {
    const p = spawnSync("dotnet",args,{input,maxBuffer:16<<20});
    if (p.error) throw p.error;
    assert.equal(p.status,0,args.join(" ")+"\n"+p.stderr+p.stdout.toString().slice(0,800));
    assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
function build(name,...flags) {
    invoke(["build","Experiments/"+name,"-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",...flags]);
}
const min = -2147483648, max = 2147483647;
const values = [0,min,max,-3,42,91,-7,5];
// Standalone project-plan inlines the original helpers with private visibility.
const library = fs.readFileSync("examples/collections/FrozenDictionary.gv","utf8")
    .replace(/^namespace FrozenCollections;/m,"namespace Probe;").replace(/^public /gm,"private ");
function emit(dir,keys,find) {
    fs.mkdirSync(dir);
    const src = path.join(dir,"Lookup.gv");
    const table = keys.reduce((d,k,i)=>`AddFrozen<int,int>(${d},${k},${values[i]})`,"StartFrozen<int,int>()");
    const lookup = find ? "FrozenFind<int,int>(Saved,k)" : "FrozenGetOr<int,int>(Saved,k,-99)";
    fs.writeFileSync(src,library+`
private const FrozenDictionary<int,int> Saved = Freeze<int,int>(${table});
public int main(int k) { return ${lookup}; }
`);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:"Lookup.gv"}));
    const plan = path.join(dir,"plan.json"), kernel = path.join(dir,"kernel");
    const bytes = invoke([compiler,"project-plan",src]);
    fs.writeFileSync(plan,bytes);
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,kernel]);
    const read = name=>fs.readFileSync(path.join(kernel,name));
    return {plan,kernel,bytes,api:read("api.json"),dll:read("GiveNumeric.dll"),wasm:read("GiveNumeric.wasm")};
}

function column(cells) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const type = digest("collection-le.v1","Array",digest("owned-tree-le.v1","scalar","int"),"");
    const bytes = Buffer.alloc(44+4*cells.length);
    bytes.write("GIVECOL1");
    bytes.write(type,8,"hex");
    bytes.writeInt32LE(cells.length,40);
    cells.forEach((v,i)=>bytes.writeInt32LE(v,44+4*i));
    return bytes;
}

function check(label,keys,offsets,queries,find) {
    const name = label+(find ? "Find" : "Get");
    const dir = path.join(out,name);
    const first = emit(dir,keys,find), again = emit(dir+"-repeat",keys,find);
    for (const part of ["bytes","api","dll","wasm"])
        assert(first[part].equals(again[part]),name+" nondeterministic "+part);
    const {plan,kernel,bytes,dll,wasm} = first;
    const doc = JSON.parse(bytes), api = JSON.parse(first.api);
    assert.equal(doc.schema,"give.scalar.v17");
    assert.equal(doc.body.schema,"monad.computation.v6");
    assert.equal(api.schema,"give.numeric.v1");
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,"int");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.assemblySha256,hash(dll));
    assert.equal(api.wasmSha256,hash(wasm));
    const slots = doc.body.exports.flatMap(e=>e.plan.steps.map(s=>s.activity));
    assert(!slots.some(s=>/^Column(Append|Set)\./.test(s.name)),"unexpected runtime construction");
    for (const cells of find ? [keys,offsets] : [keys,offsets,values]) {
        const literal = column(cells);
        assert(slots.some(s=>s.bytes===literal.toString("base64")),name+" missing literal");
        for (const binary of [wasm,dll]) {
            assert(binary.includes(literal),name+" missing column");
            assert.equal(binary.indexOf(literal),binary.lastIndexOf(literal),name+" duplicate column");
        }
    }

    // Expected results follow insertion order. Visit counts below come from
    // hand-placed slots, independently of the generated plan and JS reader.
    const rows = queries.map(([k,visits])=>{
        const i = keys.indexOf(k);
        return [BigInt(k),BigInt(find ? i : (values[i] ?? -99)),visits];
    });
    const request = rows.map(([k],i)=>JSON.stringify({id:String(i),entry:"Probe.main",args:[String(k)]})+"\n").join("");
    const cap = keys.length+1;
    for (const quota of [cap-1,cap]) {
        const raw = invoke([host,"--serve",plan,"--scalar","Probe.main","--workers","1",
            "--checked","--iteration-limit",String(quota)],request);
        const replies = raw.toString().trim().split("\n").map(JSON.parse);
        assert.equal(replies.length,rows.length);
        for (const proof of [false,true]) {
            const events = [];
            const run = GiveScalar.read(bytes,{proof,maxIterations:quota,observeIteration:e=>events.push(e)});
            for (const [i,[k,v,visits]] of rows.entries()) {
                const context = name+" "+k+" quota="+quota+" proof="+proof;
                const limited = visits>quota;
                const {id,value,failure} = replies[i];
                assert.deepEqual([id,value,failure],[String(i),limited ? null : String(v),
                    limited ? "IterationLimit" : null],context);
                events.length = 0;
                if (limited) assert.throws(()=>run(k),/iteration quota exhausted/i,context);
                else assert.equal(run(k),v,context);
                const admitted = Math.min(visits,quota);
                assert.deepEqual(events.map(e=>e.phase),["open",...Array(admitted).fill("visit"),"close"],context);
                assert.equal(events[0].count,cap,context);
                assert.equal(events.at(-1).visits,admitted,context);
            }
        }
    }

    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const abi = rows.map(([k,v])=>[k,0,v]);
    abi.push([-2147483649n,5,0n],[2147483648n,5,0n]);
    for (const [k,status,v] of abi) assert.deepEqual(run(k),[status,v],name+" Wasm "+k);

    // Use the existing two-signed-cell host, linked to this exact kernel.
    fs.writeFileSync(path.join(kernel,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const app = path.join(dir,"app");
    build("NumericHost","-p:KernelDir="+kernel,"--artifacts-path",path.join(dir,"obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    const output = invoke([path.join(app,"GiveApp.dll")],abi.map(([k])=>k+"\n").join(""));
    assert.equal(output.toString(),abi.map(([,s,v])=>s+","+v+"\n").join(""),name+" CLR");
    console.log(name,abi.length,"ABI rows",slots.length,"slots",dll.length,"CLR bytes",wasm.length,"Wasm bytes");
}

build("Library");
build("RequestHost");
for (const find of [true,false]) {
    // Both signed extrema land at slot 8. Six more keys wrap from 16 to 4.
    check("Extremes",[min,max,-1,16,33,-18,50,67],
        [4,5,6,7,8,0,0,0,1,2,0,0,0,0,0,0,3],
        [[min,1],[max,2],[-1,1],[16,2],[33,3],[-18,4],[50,5],[67,6],[84,7],
            [8,3],[-9,3],[0,6],[5,1],[min,1]],find);
    // All eight keys start at slot 16. A miss at that home needs the
    // ninth probe. Both signed extrema now miss on their first probe.
    check("Wrap",[-1,16,33,-18,50,67,84,-35],
        [2,3,4,5,6,7,8,0,0,0,0,0,0,0,0,0,1],
        [[min,1],[max,1],[-1,1],[16,2],[33,3],[-18,4],[50,5],[67,6],[84,7],[-35,8],
            [101,9],[-52,9],[0,8],[7,1],[-1,1]],find);
}
console.log("PASS sparse hash probes, deterministic plan and kernels, checked .NET, both JS modes, CLR and Wasm");
