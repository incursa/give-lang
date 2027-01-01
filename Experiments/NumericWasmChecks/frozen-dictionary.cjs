// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/frozen-dictionary.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {createHash} = require("node:crypto");
const {spawnSync} = require("node:child_process");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const save = (name,data) => { fs.writeFileSync(file(name),data); return file(name); };
const hash = b => createHash("sha256").update(b).digest("hex");
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const library = "examples/collections/FrozenDictionary.gv";
const encoding = "examples/fastid/dictionary/Encoding.gv";
const entry = "Probe.main";
function invoke(args,input="") {
    const p = spawnSync("dotnet",args,{input,maxBuffer:16<<20});
    if (p.error) throw p.error;
    assert.equal(p.status,0,args.join(" ")+"\n"+p.stderr+"\n"+p.stdout.toString().slice(0,800));
    assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
function build(project,...args) {
    invoke(["build","Experiments/"+project,"-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",...args]);
}
function source(name,body) {
    save(name+".gv.json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    return save(name+".gv","namespace Probe;\n"+body+"\n");
}
// project-plan takes a standalone source. Keep every helper body unchanged.
function local(src) {
    return fs.readFileSync(src,"utf8").replace(/^namespace [\w.]+;/m,"").replace(/^public /gm,"private ");
}
function plan(name,libs,body) {
    const src = source(name,libs.map(local).join("\n")+"\n"+body);
    return invoke([compiler,"project-plan",src]);
}

function serve(doc,scalar,rows,limited=false) {
    const request = rows.map(([k],i)=>JSON.stringify({id:String(i),entry,args:[String(k)]})).join("\n")+"\n";
    for (const flags of [["--checked"],[]]) {
        const raw = invoke([host,"--serve",doc,...(scalar ? ["--scalar",entry] : []),
            "--workers","1","--iteration-limit","0",...flags],request);
        const replies = raw.toString().trim().split("\n").map(JSON.parse);
        assert.equal(replies.length,rows.length);
        for (const [i,[k,v]] of rows.entries()) {
            const {id,value,failure,calls,publication} = replies[i];
            assert.deepEqual({id,value,failure,calls,publication},{id:String(i),value:limited ? null : String(v),
                failure:limited ? "IterationLimit" : null,calls:[],publication:null},doc+" "+k+" "+flags);
        }
    }
}

// Independently encode expected 32-bit GIVECOL1 literals (including holes).
function column(port,cells) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const type = digest("collection-le.v1","Array",digest("owned-tree-le.v1","scalar",port),"");
    const b = Buffer.alloc(44+cells.length*4);
    b.write("GIVECOL1");
    b.write(type,8,"hex");
    b.writeInt32LE(cells.length,40);
    cells.forEach((v,i)=>b.writeInt32LE(v,44+i*4));
    return b;
}
function inspect(bodies,columns) {
    assert(bodies.some(body=>body.schema==="monad.computation.v6"));
    const steps = bodies.flatMap(body=>body.exports.flatMap(e=>e.plan.steps.map(s=>s.activity)));
    assert(!steps.some(s=>/^Column(Append|Set)\./.test(s.name)),"runtime dictionary construction");
    const bytes = steps.filter(s=>s.name==="Bytes").map(s=>s.bytes);
    assert.deepEqual(new Set(bytes),new Set(columns.map(b=>b.toString("base64"))));
    return steps.length;
}
function numeric(name,key,src,columns,abi) {
    const dir = file(name+"-kernel");
    invoke([compiler,"compile-plan","--target","cil,wasm",src,dir]);
    const read = f=>fs.readFileSync(path.join(dir,f));
    const api = JSON.parse(read("api.json")), dll = read("GiveNumeric.dll"), wasm = read("GiveNumeric.wasm");
    assert.equal(api.planSha256,hash(fs.readFileSync(src)));
    assert.equal(api.assemblySha256,hash(dll));
    assert.equal(api.wasmSha256,hash(wasm));
    assert.deepEqual(api.leaves,[key]);
    assert.equal(api.output,"int");
    assert.equal(api.schema,key==="char" ? "give.numeric.v2" : "give.numeric.v1");
    for (const binary of [dll,wasm]) for (const b of columns) {
        assert(binary.includes(b),name+" missing static column");
        assert.equal(binary.indexOf(b),binary.lastIndexOf(b),name+" duplicate static column");
    }
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const k of key==="char" ? [-1n,0xd800n,0x110000n] : [-2147483649n,2147483648n])
        abi.push([k,5,0n]);
    for (const [k,status,v] of abi) assert.deepEqual(run(k),[status,v],name+" Wasm "+k);

    // Bind the existing compiled host directly to this DLL. Both ABI cells are signed.
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const app = file(name+"-app");
    build("NumericHost","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    const output = invoke([path.join(app,"GiveApp.dll")],abi.map(([k])=>k+"\n").join(""));
    assert.equal(output.toString(),abi.map(([,s,v])=>s+","+v+"\n").join(""),name+" CLR");
    console.log(name,api.schema,"CLR bytes",dll.length,"Wasm bytes",wasm.length,"ABI rows",abi.length);
}

function dense(name,key,body,codes,values,queries) {
    const char = key==="char";
    const libs = char ? [library,encoding] : [library];
    const imports = "import FrozenCollections;\n"+(char ? "import Incursa.Encoding;\n" : "");
    const low = Math.min(...codes), high = Math.max(...codes);
    const offsets = Array(high-low+1).fill(0);
    codes.forEach((code,i)=>offsets[code-low]=i+1);
    const columns = [column(key,codes),column("int",values),column("int",offsets)];
    const rows = queries.map(k=>{
        const code = char ? k.codePointAt(0) : Number(k);
        const index = codes.indexOf(code);
        // Count the offset window, read a slot only in range, read a value only on a hit.
        const charges = [columns[2].length];
        if (low<=code && code<=high) charges.push(columns[2].length);
        if (index>=0) charges.push(columns[1].length);
        return [k,BigInt(values[index] ?? -1),charges];
    });
    const pkg = invoke([compiler,"package",...libs,source(name+"Import",imports+body)]);
    const doc = JSON.parse(pkg);
    assert.equal(doc.schema,"give.entries.v15");
    assert.deepEqual(doc.exports,char ? ["Incursa.Encoding.EncodingAlphabet",entry] : [entry]);
    inspect(doc.bodies,columns);
    serve(save(name+".json",pkg),false,rows);

    const data = plan(name,libs,body), src = save(name+".plan.json",data);
    const scalar = JSON.parse(data);
    assert.equal(scalar.schema,"give.scalar.v17");
    const slots = inspect([scalar.body],columns);
    serve(src,true,rows);
    for (const proof of [false,true]) {
        const charges = [];
        const run = GiveScalar.read(data,{proof,maxIterations:0,chargeColumnBytes:n=>charges.push(n),
            observeIteration:event=>assert.fail("unexpected loop "+JSON.stringify(event))});
        for (const [k,v,expected] of rows) {
            charges.length=0;
            assert.equal(run(k),v,name+" JS "+k+" proof="+proof);
            assert.deepEqual(charges,expected,name+" guarded reads "+k);
        }
    }
    console.log(name,"rows",rows.length,"offsets",offsets.length,"visits 0","plan bytes",data.length,"slots",slots);
    const abi = rows.map(([k,v])=>[char ? BigInt(k.codePointAt(0)) : k,0,v]);
    numeric(name,key,src,columns,abi);
    return data;
}

build("Library");
build("RequestHost");
const alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
const lookup = snapshot=>`
private FrozenDictionary<char,int> Build(string keys) {
    var table = StartFrozen<char,int>();
    var position = 0;
    foreach (var key in keys) {
        table = AddFrozen<char,int>(table,key,position);
        position = position + 1;
    }
    return table;
}
private const FrozenDictionary<char,int> Saved = ${snapshot};
public int main(char k) { return FrozenGetOr<char,int>(Saved,k,-1); }
`;

// Same source without Freeze must actually exceed the zero-visit limit.
const plain = plan("Plain",[library,encoding],lookup("Build(EncodingAlphabet())"));
const control = [["Z",31n],["U",-1n]];
serve(save("Plain.plan.json",plain),true,control,true);
for (const proof of [false,true]) {
    const limited = GiveScalar.read(plain,{proof,maxIterations:0});
    let visits = 0;
    const scan = GiveScalar.read(plain,{proof,observeIteration:e=>{ if (e.phase==="visit") visits++; }});
    for (const [k,v] of control) {
        assert.throws(()=>limited(k),/iteration quota exhausted/i);
        visits=0;
        assert.equal(scan(k),v);
        assert.equal(visits,32);
    }
}
console.log("Unindexed Z and U each took 32 JS visits and exhausted the zero-visit limit in .NET and JS");
const indexed = dense("Alphabet","char",lookup("Freeze<char,int>(Build(EncodingAlphabet()))"),
    Array.from(alphabet,c=>c.codePointAt(0)),Array.from(alphabet,(_,i)=>i),
    [...Array.from({length:128},(_,i)=>String.fromCodePoint(i)),"🚆","\u{10ffff}","Z","U"]);

// The numeric ABI has no visit counter. In separate copies make the first
// key an invalid Unicode scalar. Even Count on that column now faults.
// Only the unindexed control should demand the corrupt key window.
const keys = column("char",Array.from(alphabet,c=>c.codePointAt(0)));
for (const [name,original,usesIndex] of [["PlainBadKeys",plain,false],["IndexedBadKeys",indexed,true]]) {
    const doc = JSON.parse(original);
    const matches = doc.body.exports.flatMap(e=>e.plan.steps).filter(s=>s.activity.bytes===keys.toString("base64"));
    assert.equal(matches.length,1);
    const corrupt = Buffer.from(keys);
    corrupt.writeUInt32LE(0x110000,44);
    matches[0].activity.bytes = corrupt.toString("base64");
    const data = Buffer.from(JSON.stringify(doc));
    const abi = control.map(([k,v])=>[BigInt(k.codePointAt(0)),usesIndex ? 0 : 5,usesIndex ? v : 0n]);
    numeric(name,"char",save(name+".plan.json",data),[],abi);
}

console.log("Corrupt scan keys gave status 5 without Freeze, Z=31 and U=-1 with Freeze in CLR and Wasm");

// Out-of-order keys, a hole, a stored zero and an opposite extreme that
// would overflow subtraction before the range guard.
dense("Signed","int",`
private const FrozenDictionary<int,int> Saved = Freeze<int,int>(
    AddFrozen<int,int>(AddFrozen<int,int>(AddFrozen<int,int>(StartFrozen<int,int>(),
        -2147483646,0),-2147483648,2147483647),-2147483645,-2147483648));
public int main(int k) { return FrozenGetOr<int,int>(Saved,k,-1); }
`,[-2147483646,-2147483648,-2147483645],[0,2147483647,-2147483648],
    [-2147483648n,-2147483647n,-2147483646n,-2147483645n,-2147483644n,0n,2147483647n,-2147483648n]);
console.log("PASS frozen dictionary direct reads in checked and guided .NET and JS, CLR and Wasm");
