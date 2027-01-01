// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// With Experiments/Library built in Release, run from the checkout root:
// node Experiments/PipelineJS/record-state.cjs [NEW_DIRECTORY]
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
require("./scalar.js");

const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const entry = "Demo.main";
const root = process.argv[2] ? path.resolve(process.argv[2]) : path.resolve("tmp");
fs.mkdirSync(root,{recursive:!process.argv[2]});
const out = process.argv[2] ? root : fs.mkdtempSync(path.join(root,"record-state."));
const save = (name,data)=>{ const dest = path.join(out,name); fs.writeFileSync(dest,data); return dest; };

function dotnet(args,input="",reject) {
    const p = spawnSync("dotnet",args,{input});
    if (p.error) throw p.error;
    assert.equal(p.status,reject ? 1 : 0,args.join(" ")+"\n"+p.stderr+p.stdout);
    if (reject) {
        assert.equal(p.stdout.length,0);
        assert.match(p.stderr.toString(),reject);
    } else assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
// Use the same checked scalar route as give serve. Keep the host build local.
const artifacts = path.join(out,"build");
dotnet(["build","Experiments/RequestHost","-c","Release","-m:2","-nr:false","-v:q",
    "-p:NuGetAudit=false","--artifacts-path",artifacts]);
const host = path.join(artifacts,"bin/RequestHost/release/RequestHost.dll");
const serve = file=>[host,"--serve",file,"--scalar",entry,"--workers","1","--checked"];
const activities = e=>e.plan.steps.map(s=>s.activity);
function compile(name,source,type,captures=0) {
    const src = save(name+".gv","namespace Demo;\n"+source);
    save(name+".gv.json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    const bytes = dotnet([compiler,"project-plan",src]);
    const file = save(name+".plan.json",bytes);
    const doc = JSON.parse(bytes);
    assert.equal(doc.schema,"give.scalar.v12");
    assert.equal(doc.body.schema,"monad.computation.v1");
    assert.equal(doc.body.exports.length,2);
    const [main,step] = doc.body.exports;
    const outer = activities(main), inner = activities(step);
    assert(![...outer,...inner].some(a=>a.name.startsWith("call.") || a.name==="Record"));
    const loop = outer.find(a=>a.name==="Iterate."+step.name);
    assert.equal(loop.type,type);
    assert.equal(loop.inputs.length,2+captures);
    assert.equal(outer[loop.inputs[1]-1].name,"BlockState");
    assert.equal(inner[0].type,type);
    assert.equal(inner.at(-1).name,"BlockResult");
    assert.equal(inner.at(-1).type,"iteration."+type);
    return {name,bytes,file};
}

const div = "DivisionByZero", contract = "Contract", limit = "IterationLimit";
// Each case gives input, expected value or failure, and exact admitted visits.
// null means the loop never opened, distinct from opening an empty range.
function check({name,bytes,file},maxIterations,rows) {
    const input = rows.map(([n],i)=>JSON.stringify({id:String(i),entry,args:[String(n)]})+"\n").join("");
    const result = dotnet([...serve(file),"--iteration-limit",String(maxIterations)],input);
    const checked = result.toString().trim().split("\n").map(JSON.parse);
    assert.equal(checked.length,rows.length);
    const context = name+" quota="+maxIterations;
    for (const [i,[n,v]] of rows.entries()) {
        const {id,value,failure,calls,publication} = checked[i];
        assert.deepEqual({id,value,failure,calls,publication},{id:String(i),value:typeof v==="number" ? String(v) : null,
            failure:typeof v==="string" ? v : null,calls:[],publication:null},context+" checked "+n);
    }
    for (const proof of [false,true]) {
        const events = [];
        const run = GiveScalar.read(bytes,{proof,maxIterations,observeIteration:e=>events.push([e.phase,e.visits])});
        for (const [i,[n,,visits]] of rows.entries()) {
            events.length = 0;
            const label = context+" JS proof="+proof+" input="+n;
            const {value,failure} = checked[i];
            if (failure===limit) assert.throws(()=>run(BigInt(n)),{name:"RangeError",message:/iteration quota exhausted/i},label);
            else if (failure) assert.throws(()=>run(BigInt(n)),{code:failure===div ? 2n : 4n},label);
            else assert.equal(run(BigInt(n)),BigInt(value),label);
            assert.deepEqual(events,visits===null ? [] : [["open",0],
                ...Array.from({length:visits},(_,j)=>["visit",j+1]),["close",visits]],label);
        }
    }
    console.log(context,"passed",rows.length,"rows");
}

const box = "private record Box { int value; }\n";
const seed = compile("Overwrite",box+`
private int Unwrap(Box b) { return b.value; }
public int main(int n) {
    var b = Box(1 / 0);
    for (var i = 0; i < n; i++) { b = Box(40 + i); }
    return Unwrap(b);
}
`,"locals.int");
check(seed,0,[[0,div,0],[1,limit,0],[-1,div,0]]);
check(seed,3,[[1,40,1],[3,42,3],[4,limit,3],[0,div,0],[2,41,2]]);

// When n=2 the captured scale would fault. Only the two nested position
// fields are demanded, including the cross-field dependency in Advance.
const nested = compile("Capture",`
private record Cell { int x; int y; }
private record State { Cell pos; int scale; }
private State Advance(State s, State delta) {
    return State(Cell(s.pos.x + delta.pos.y, s.pos.y + delta.pos.x), s.scale + delta.scale);
}
public int main(int n) {
    var step = State(Cell(n, 3), 10 / (n - 2));
    var s = State(Cell(1, 2), 7);
    for (var i = 0; i < n; i++) { s = Advance(s, step); }
    return s.pos.x * 100 + s.pos.y * 10 + if (n == 2) { 0 } else { s.scale };
}
`,"locals.int.int.int",3);
check(nested,4,[[0,127,0],[1,427,1],[2,760,2],[3,1147,3],[4,1507,4],[5,limit,4],[2,760,2]]);

const bound = result=>box+`
public int main(int n) {
    var b = Box(Require(false, 8));
    for (var i = 0; i < 4 / n; i++) { b = Box(i); }
    return ${result};
}
`;
check(compile("Bound",bound("b.value"),"locals.int"),4,
    [[0,div,null],[-1,contract,0],[5,contract,0],[1,3,4],[2,1,2]]);
const guarded = compile("Guarded",bound("if (n == 0) { 42 } else { b.value }"),"locals.int");
check(guarded,0,[[0,42,null],[1,limit,0],[5,contract,0]]);

// The result ignores b entirely. The serial predecessor still commits on
// every admitted visit and has no effect when the second visit is refused.
const serial = compile("Serial",box+`
public int main(int n) {
    var b = Box(8);
    for (var i = 0; i < n; i++) {
        serial watch { var test = 8 / (1 - i); }
        b = Box(i);
    }
    return 99;
}
`,"locals.int");
check(serial,1,[[2,limit,1],[1,99,1]]);
check(serial,3,[[0,99,0],[1,99,1],[2,div,2],[3,div,2],[1,99,1]]);

// Both the state and the early record return carry a dormant failing sibling.
const early = compile("Early",`
private record Pair { int value; int bad; }
private Pair Read(int n) {
    var s = Pair(1, 1 / 0);
    for (var i = 0; i < n; i++) {
        if (i == 2) { return s; }
        s = Pair(s.value + i + 2, s.bad);
    }
    return Pair(s.value + 100, s.bad);
}
public int main(int n) { return Read(n).value; }
`,"locals.int.int.bool.int.int");
check(early,2,[[3,limit,2],[2,106,2]]);
check(early,3,[[0,101,0],[1,103,1],[2,106,2],[3,6,3],[2147483647,6,3]]);

function reject({bytes},name,change,reason) {
    const doc = JSON.parse(bytes);
    const slots = doc.body.exports.flatMap(activities);
    change(slots,doc);
    const bad = Buffer.from(JSON.stringify(doc));
    for (const proof of [false,true])
        assert.throws(()=>GiveScalar.read(bad,{proof}),/Invalid .*slot|Wrong scalar schema/,name);
    dotnet(serve(save(name+".bad.json",bad)),"",reason);
}
reject(seed,"Downgrade",(_,d)=>d.schema="give.scalar.v11",/version/);
reject(seed,"Width",a=>a.find(s=>s.name==="BlockState").inputs.pop(),/state or field/);
reject(guarded,"Field",a=>a.find(s=>s.name==="BlockField.0").name="BlockField.1",/state or field/);
reject(nested,"Capture",a=>a.find(s=>s.name.startsWith("Iterate.")).inputs.pop(),/scalar operation/);
reject(early,"Result",a=>a.find(s=>s.name==="BlockResult").inputs.reverse(),/iteration result/);
reject(serial,"After",a=>{
    const result = a.find(s=>s.name==="BlockResult");
    assert(result.after.length>0);
    result.after = [result.id];
},/dependency/);
if (!process.argv[2]) fs.rmSync(out,{recursive:true});
console.log("PASS carried records, exact visits and six malformed plans in checked .NET and both JS modes");
