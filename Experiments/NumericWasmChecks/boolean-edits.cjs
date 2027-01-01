// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/boolean-edits.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const library = "Experiments/Library/bin/Release/net10.0/Give.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const cli = (...args)=>execFileSync("dotnet",[library,...args],{maxBuffer:8<<20,stdio:"pipe"});
const hash = data=>createHash("sha256").update(data).digest("hex");
const steps = doc=>doc.body.exports[0].plan.steps.map(s=>s.activity);
const cell = (port,n)=>port==="bool" ? Boolean(n) : BigInt(n);

function compile(port,name,body) {
    const src = file(port+name+".gv");
    const [zero,one] = port==="bool" ? ["false","true"] : ["0","1"];
    fs.writeFileSync(src,`namespace Flags;
private const ${port}[] Base=Append(Append(${port}[](),${zero}),${one});
${body}`);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(src)}));
    const raw = cli("project-plan",src);
    assert.equal(JSON.parse(raw).schema,"give.scalar.v17");
    return raw;
}

const read = p=>`public ${p} main(int i){return Base[i];}`;
const request = p=>`private record Query { int mode; int i; int j; int divisor; ${p} value; }`;
const edit = p=>`${request(p)}
public ${p} main(Query q) {
    var v=Require(12/q.divisor>0,q.value);
    var set=ReplaceAt(Base,q.i+1-1,v);
    var selected=if(q.mode==1){Append(Base,v)}else{set};
    var hidden=ReplaceAt(set,q.i,Base[1]);
    return if(q.mode<0){q.value}else{if(q.mode==2){hidden[q.j]}else{selected[q.j]}};
}`;
const scan = p=>`${request(p)}
private int Find(${p}[] list, ${p} value) {
    var found=-1;
    for(var i=0; i<Count(list); i++){
        if(list[i]==value){found=i;break;}
    }
    return found;
}
public int main(Query q) {
    var first=ReplaceAt(Base,1,Base[0]);
    var selected=if(q.mode==1){Append(first,q.value)}else{ReplaceAt(first,q.i,q.value)};
    return 10*Find(selected,q.value)+Find(Base,q.value);
}`;

// The same two cells have identical payloads but distinct schema digests.
function column(port,tail=1) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const shape = digest("owned-tree-le.v1","scalar",port);
    const type = digest("collection-le.v1","Array",shape,"");
    return Buffer.concat([Buffer.from("GIVECOL1"),Buffer.from(type,"hex"),Buffer.from([2,0,0,0,0,tail])]);
}

// Read-only controls pin the Give plan, then the pre-widening CLR and Wasm images.
const pins = {
    bool:["12769fbc08c8cb5cefaa915bfbbecec07b12ae5ba042a4852d546e6a1bc443ce",
        "233d6e7c03a59e0c0c952f30495833e51cc4a9015a52496440cae18c24cef62d",
        "a4d75cba8da05a08d5c14675778a899aa9064637a9c3a4208aa0ac4662f5e9de"],
    bit:["db191981b995cdfe77a621b118ce7b607ab5d476753acd70891eb429cc944ed6",
        "e917a58b8c23dac5d4b1ca44f28bba01e4ced0fc0961bfb5bb3c22990c265ec8",
        "ed29da8af2556699c3626bd5ea9f132e367434d3dc1cf6f4b0efd93e6f1fa764"]
};

const query = port=>(mode,i,j,divisor,value)=>({type:"Query",fields:{
    mode:BigInt(mode),i:BigInt(i),j:BigInt(j),divisor:BigInt(divisor),value:cell(port,value)
}});
const record = port=>["int","int","int","int",port];

// Rows hold arguments, status and an optional result. Noncanonical cells
// are tested at the raw transport boundary separately from typed JS values.
function check(port,label,bytes,leaves,output,typed,argument,invalid=[]) {
    const name = port+label, plan = file(name+".json");
    fs.writeFileSync(plan,bytes);
    for (const proof of [false,true]) {
        const run = GiveScalar.read(bytes,{proof});
        for (const [args,status,result] of typed) {
            const call = ()=>run(argument(...args));
            const context = name+" JS proof="+proof+" "+args;
            if (status) assert.throws(call,{code:BigInt(status)},context);
            else assert.equal(call(),cell(output,result),context);
        }
    }
    const rows = [...typed,...invalid.map(args=>[args,5]),typed.find(([,s])=>s===0)];
    const input = rows.map(([args])=>args.join(",")+"\n").join("");
    const expected = rows.map(([,s,v=0])=>s+","+v+"\n").join("");
    const batch = (...args)=>execFileSync("dotnet",args,{input,encoding:"utf8"});
    assert.equal(batch(host,plan),expected,name+" checked");

    const kernel = file(name+"-kernel");
    cli("compile-plan","--target","cil,wasm",plan,kernel);
    const get = f=>fs.readFileSync(path.join(kernel,f));
    const api = JSON.parse(get("api.json")), wasm = get("GiveNumeric.wasm");
    assert.equal(api.schema,port==="bool" ? "give.numeric.v1" : "give.numeric.v2");
    assert.deepEqual(api.leaves,leaves);
    assert.equal(api.output,output);
    const hashes = [hash(bytes),hash(get("GiveNumeric.dll")),hash(wasm)];
    assert.deepEqual([api.planSha256,api.assemblySha256,api.wasmSha256],hashes);
    if (label==="Static") assert.deepEqual(hashes,pins[port],name+" images changed");
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const [args,status,result=0] of rows)
        assert.deepEqual(run(...args.map(BigInt)),[status,BigInt(result)],name+" Wasm "+args);

    const flags = "0".repeat(leaves.length+1);
    fs.writeFileSync(path.join(kernel,"PublishedCells.g.cs"),
        `internal static class PublishedCells { internal const string Unsigned = "${flags}"; }\n`);
    const app = file(name+"-app");
    execFileSync("dotnet",["build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+kernel,"--artifacts-path",file(name+"-obj"),"-o",app]);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,rows.length,"ABI rows,",typed.length,"typed rows per JS mode");
}

function changes(port) {
    const raw = compile(port,"Edit",edit(port));
    const doc = JSON.parse(raw), ops = steps(doc);
    for (const op of ["ColumnSet","ColumnAppend","ColumnGet"])
        assert(ops.some(a=>a.name===op+"."+port));
    const tables = ops.filter(a=>a.name==="Bytes");
    assert(tables.length);
    for (const a of tables) assert.deepEqual(Buffer.from(a.bytes,"base64"),column(port));
    const rows = [];
    for (const v of [0,1]) {
        for (const mode of [0,1,2]) {
            for (const i of [-1,0,1,2]) {
                for (const j of [-1,0,1,2,3]) {
                    const args = [mode,i,j,1,v];
                    const cells = [0,1];
                    if (mode===1) cells.push(v);
                    else if (i<0 || i>=cells.length) { rows.push([args,3]); continue; }
                    else cells[i] = mode===2 ? 1 : v;
                    rows.push(cells[j]===undefined ? [args,3] : [args,0,cells[j]]);
                }
            }
        }
    }
    // The first update is demanded even if the next replaces the same
    // cell. A checked i+1-1 may overflow before the value is demanded.
    // The append arm skips that index entirely.
    rows.push([[-1,-1,2,0,1],0,1],[[2,0,0,0,1],2],[[2,-1,3,0,1],2],[[1,2,3,-1,1],4],
        [[0,2147483647,0,0,0],1],[[1,2147483647,2,1,1],0,1],[[1,0,-2147483648,1,1],3]);
    check(port,"Edit",raw,record(port),port,rows,query(port),
        [[-1,0,0,0,2],[0,0,0,0,-1],[1,-2147483649,0,0,0],[1,0,0,0,255]]);

    // Keep all literal origins identical. Corrupt row one, including
    // cases that only touch row zero or never demand the edit.
    for (const a of tables) a.bytes = column(port,port==="bit" ? 2 : 255).toString("base64");
    check(port,"Corrupt",Buffer.from(JSON.stringify(doc)),record(port),port,[
        [[-1,0,0,0,0],0,0],[[0,0,0,1,1],5],[[1,0,0,1,0],5],[[0,-1,3,1,0],5],
        [[0,-1,0,0,0],2],[[0,2147483647,1,0,1],1],[[1,0,0,-1,1],4],[[2,1,0,1,0],5]
    ],query(port));
}

function capture(port) {
    const raw = compile(port,"Scan",scan(port));
    const loops = steps(JSON.parse(raw)).filter(a=>a.name.startsWith("Iterate."));
    assert.equal(loops.length,2);
    assert.equal(loops[0].name,loops[1].name);
    const rows = [];
    for (const v of [0,1]) {
        for (const [mode,i] of [[0,0],[0,1],[1,-1],[0,2]]) {
            const args = [mode,i,0,1,v];
            const cells = [0,0];
            if (mode===1) cells.push(v);
            else if (i===2) { rows.push([args,3]); continue; }
            else cells[i]=v;
            rows.push([args,0,10*cells.indexOf(v)+[0,1].indexOf(v)]);
        }
    }
    check(port,"Scan",raw,record(port),"int",rows,query(port));
}

function capacity(port) {
    const one = port==="bool" ? "true" : "1";
    const doc = JSON.parse(compile(port,"Cap",`public int main(int n) {
        var a=Append(Base,${one});
        var b=if(n==0){a}else{Append(a,${one})};
        return if(n<0){Count(Append(Append(a,${one}),${one}))}else{Count(Append(b,${one}))};
    }`));
    const tables = steps(doc).filter(a=>a.name==="Bytes");
    assert.equal(tables.length,1);
    // A fixed and a dynamically selected extent reach the same limit.
    const limit = (1<<20)-44;
    const data = Buffer.alloc((1<<20)-2);
    column(port).copy(data);
    data.writeUInt32LE(limit-2,40);
    tables[0].bytes = data.toString("base64");
    check(port,"Cap",Buffer.from(JSON.stringify(doc)),["int"],"int",[
        [[0],0,limit],[[1],5],[[-1],5]
    ],BigInt);

    // Identical widths cannot justify a different schema, even at Count.
    const count = steps(doc).find(a=>a.name==="ColumnCount."+port);
    count.name = port==="bool" ? "ColumnCount.bit" : "ColumnCount.bool";
    const input = file(port+"Mismatch.json"), dir = file(port+"Mismatch");
    fs.writeFileSync(input,JSON.stringify(doc));
    assert.throws(()=>cli("compile-plan","--target","cil,wasm",input,dir),e=>e.status===1 &&
        e.stdout.length===0 && /GV3010:.*ColumnCount/.test(e.stderr.toString()));
    assert(!fs.existsSync(dir));
}

for (const p of ["bool","bit"]) {
    check(p,"Static",compile(p,"Static",read(p)),["int"],p,[
        [[0],0,0],[[1],0,1],[[-1],3],[[2],3]
    ],BigInt);
    changes(p);
    capture(p);
    capacity(p);
}
