// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/column-updates.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const min = -2147483648, max = 2147483647;
function invoke(args,input="",reject) {
    const p = spawnSync("dotnet",args,{input,maxBuffer:16<<20});
    if (p.error) throw p.error;
    assert.equal(p.status,reject ? 1 : 0,args.join(" ")+"\n"+p.stderr);
    if (reject) {
        assert.equal(p.stdout.length,0);
        assert.match(p.stderr.toString(),reject);
    } else assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
function build(project,...args) {
    invoke(["build","Experiments/"+project,"-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",...args]);
}
function compile(name,body) {
    const src = file(name+".gv");
    fs.writeFileSync(src,`namespace Demo;
private record Query { int i; int v; int j; }
private const int[] Saved = Append(Append(int[](),3),5);
public int main(Query q) { ${body} }
`);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    const bytes = invoke([compiler,"project-plan",src]);
    const plan = JSON.parse(bytes);
    assert.equal(plan.schema,"give.scalar.v17");
    assert(plan.body.exports[0].plan.steps.some(s=>/^Column(Append|Set)\.int$/.test(s.activity.name)),name);
    return bytes;
}
function check(name,bytes,rows) {
    // [write index, value, query index, status, payload]. The last row
    // repeats after faults to catch writes surviving across invocations.
    const plan = file(name+".json");
    fs.writeFileSync(plan,bytes);
    const cases = [...rows,rows[0]];
    for (const proof of [false,true]) {
        const run = GiveScalar.read(bytes,{proof});
        for (const [i,v,j,code,value=0] of cases) {
            const call = ()=>run({type:"Query",fields:{i:BigInt(i),v:BigInt(v),j:BigInt(j)}});
            if (code) assert.throws(call,{code:BigInt(code)},name+" JS "+[i,v,j]);
            else assert.equal(call(),BigInt(value),name+" JS "+[i,v,j]);
        }
    }

    // ABI validation precedes demand, even for a skipped write.
    cases.push([min-1,1,-1,5],[0,max+1,-1,5],[1,0,max+1,5],rows[0]);
    const input = cases.map(r=>r.slice(0,3).join(",")+"\n").join("");
    const expected = cases.map(([,,,s,v=0])=>s+","+v+"\n").join("");
    assert.equal(invoke([host,plan],input).toString(),expected,name+" checked");

    const dir = file(name+"-kernel");
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,dir]);
    const read = f=>fs.readFileSync(path.join(dir,f));
    const api = JSON.parse(read("api.json")), wasm = read("GiveNumeric.wasm");
    assert.equal(api.schema,"give.numeric.v1");
    assert.deepEqual(api.leaves,["int","int","int"]);
    assert.equal(api.output,"int");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.wasmSha256,hash(wasm));
    assert.equal(api.assemblySha256,hash(read("GiveNumeric.dll")));
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const [i,v,j,status,value=0] of cases)
        assert.deepEqual(run(BigInt(i),BigInt(v),BigInt(j)),[status,BigInt(value)],name+" Wasm "+[i,v,j]);

    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "0000"; }\n');
    const app = file(name+"-app");
    build("NumericHost","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(invoke([path.join(app,"GiveApp.dll")],input).toString(),expected,name+" CLR");
    console.log("PASS",name,cases.length,"ABI rows",api.wasmSha256);
}

build("Library");
build("NumericHost");
check("Snapshots",compile("Snapshots",`
    var old = Append(Append(int[](),3),5);
    var next = ReplaceAt(old,q.i,q.v);
    return next[q.j]+old[q.j];`),[
    [0,9,0,0,12],[1,-2,1,0,3],[1,0,0,0,6],[0,max,1,0,10],[0,min,0,0,min+3],
    [1,max,1,1],[-1,3,0,3],[2,3,0,3],[0,1,2,3],[0,1,min,3],[max,5,1,3]
]);

check("Chain",compile("Chain",`
    var a = Append(Saved,q.v);
    var b = ReplaceAt(a,q.i,17);
    var c = ReplaceAt(b,q.j,19);
    return if (q.j == -1) { a[2] } else { c[q.i]+b[q.j]+a[0]+Count(c) };`),[
    [0,8,0,0,42],[1,8,0,0,26],[0,8,2,0,31],[2,8,2,0,42],
    [0,max,2,1],[3,8,0,3],[0,8,3,3],[-1,min,-1,0,min],[max,max,-1,0,max]
]);

const guarded = compile("Guarded",`
    var changed = ReplaceAt(Saved,q.i,12/q.v);
    return if (q.j < 0) { -7 } else { Require(q.j != 4,changed[q.j]) };`);
check("Guarded",guarded,[
    [1,2,1,0,6],[0,-2,0,0,-6],[1,1,0,0,3],[0,0,1,2],[7,0,0,2],
    [7,1,0,3],[0,1,2,3],[7,0,4,4],[7,0,-1,0,-7]
]);

// Legal opaque bytes with a corrupt type digest. An operand failure occurs
// before column validation, which in turn precedes the write bounds check.
const broken = JSON.parse(guarded);
const literal = broken.body.exports[0].plan.steps.find(s=>s.activity.name==="Bytes").activity;
const data = Buffer.from(literal.bytes,"base64");
data[8] ^= 1;
literal.bytes = data.toString("base64");
check("Malformed",Buffer.from(JSON.stringify(broken)),[
    [7,0,-1,0,-7],[0,1,0,5],[7,1,0,5],[7,0,0,2],[7,0,4,4]
]);

check("Count",compile("Count",`
    var x = ReplaceAt(Saved,q.i,12/q.v);
    return Require(q.j != 0,Count(x));`),[
    [1,2,1,0,2],[2,1,1,3],[0,0,1,2],[2,0,0,4]
]);

// Exercise the full chain budget, including reads through to the literal.
function edits(n,join=false) {
    const result = join ? "var b = if(q.i<0){Saved}else{a}; return b[q.j];" : "return a[q.j];";
    return compile((join ? "JoinedEdits" : "Edits")+n,"var a = Saved;\n" +
        Array.from({length:n},(_,k)=>"a = ReplaceAt(a,q.i,q.v+"+k+");").join("\n") +
        "\n"+result);
}
check("Limit",edits(32),[
    [0,1,0,0,32],[0,2,1,0,5],[1,3,1,0,34],[0,max,1,1],[2,0,0,3]
]);

// A column can fill exactly one MiB. The first append fits, but the
// next is invalid even if only its count is requested.
const capacity = JSON.parse(compile("Capacity",`
    var a = Append(Saved,q.v);
    return if (q.i == 0) { Count(a) } else { Count(Append(a,q.j)) };`));
const base = capacity.body.exports[0].plan.steps.find(s=>s.activity.name==="Bytes").activity;
const full = Buffer.alloc((1<<20)-4);
Buffer.from(base.bytes,"base64").copy(full);
const maximum = ((1<<20)-44)/4;
full.writeUInt32LE(maximum-1,40);
base.bytes = full.toString("base64");
check("Capacity",Buffer.from(JSON.stringify(capacity)),[
    [0,1,0,0,maximum],[1,2,3,5]
]);

function refuse(name,bytes,reason,input,expected) {
    const plan = file(name+".json"), dir = file(name+"-kernel");
    fs.writeFileSync(plan,bytes);
    assert.equal(invoke([host,plan],input+"\n").toString(),"0,"+expected+"\n",name+" checked");
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,dir],"",reason);
    assert(!fs.existsSync(dir));
}
refuse("TooMany",edits(33),/GV3011/,"1,5,1",37);
// A legal scalar program may inspect the serialized bytes. The virtual
// update cannot be passed to that operation, even on a guarded path.
const escaped = JSON.parse(guarded);
const read = escaped.body.exports[0].plan.steps.find(s=>s.activity.name==="ColumnGet.int").activity;
read.name = "ByteAt";
refuse("Raw",Buffer.from(JSON.stringify(escaped)),/GV3010:.*ByteAt/,"0,2,0",71);
console.log("PASS checked-only controls for excess edits and raw byte access");

// An unselected edit must not demand its index or value. Reading an
// untouched row of the selected column still demands the whole update.
const joined = compile("Join",`
    var chosen = if (q.i < 0) { Saved } else { ReplaceAt(Saved,q.i,12/q.v) };
    return chosen[q.j];`);
check("Join",joined,[
    [-1,0,0,0,3],[min,0,1,0,5],[-1,0,2,3],[1,2,1,0,6],[0,-3,0,0,-4],
    [0,1,1,0,5],[0,0,1,2],[2,0,0,2],[2,1,0,3],[max,1,1,3],[0,1,min,3]
]);

// Both paths append one row. Check the selected appended value, a
// subsequent write, the untouched literal and a count-only demand.
check("AppendJoin",compile("AppendJoin",`
    var a = if (q.i < 0) { Append(Saved,18/q.v) } else { Append(Saved,q.v+1) };
    var b = ReplaceAt(a,1,7);
    return if (q.j == -1) { Count(b) } else { b[q.j] };`),[
    [-1,3,2,0,6],[1,3,2,0,4],[1,0,2,0,1],[-1,max,2,0,0],[0,min,2,0,min+1],
    [0,0,0,0,3],[-1,3,1,0,7],[-1,0,1,2],[1,max,0,1],[1,max,-1,1],
    [-1,0,-1,2],[0,0,-1,0,3],[0,1,3,3]
]);

// The edited and unedited arms must start with byte-identical columns.
const changed = JSON.parse(joined);
const cells = changed.body.exports[0].plan.steps.map(s=>s.activity);
const choice = cells.find(a=>a.name==="Select" && a.type==="bytes");
const original = cells[choice.inputs[1]-1];
const other = Buffer.from(original.bytes,"base64");
other.writeInt32LE(4,44);
original.bytes = other.toString("base64");
refuse("DifferentBase",Buffer.from(JSON.stringify(changed)),/GV3010/,"-1,0,0",4);

check("EditedCapture",compile("EditedCapture",`
    var changed = if (q.i < 0) { Saved } else { ReplaceAt(Saved,q.i,q.v) };
    var total = 0;
    for (var k=0; k<q.j; k++) { total = total + changed[k]; }
    return total;`),[
    [1,9,2,0,12],[0,4,1,0,4],[-1,9,2,0,8],[2,1,0,0,0],[2,1,1,3],[0,max,2,1],[1,9,3,3]
]);

// A join consumes one level on its longest path. Its guard still protects
// the entire chain when both the index and increment would fail.
check("JoinLimit",edits(31,true),[
    [1,9,1,0,39],[-1,max,0,0,3],[1,max,0,1],[0,9,1,0,5],[2,0,0,3]
]);
refuse("TooDeep",edits(32,true),/GV3011/,"1,9,1",40);

// Short paths can still exceed the shared expansion budget because both
// branches reference their predecessor at each level.
const branching = Array.from({length:12},(_,k)=>
    "a = if (q.i == "+k+") { ReplaceAt(a,1,q.v) } else { a };").join("\n");
refuse("Expanded",compile("Expanded","var a = Saved;\n"+branching+"\nreturn a[q.j];"),
    /GV3011:.*4096/,"1,9,1",9);
console.log("PASS join limits, unequal base refusal and edited captures");
