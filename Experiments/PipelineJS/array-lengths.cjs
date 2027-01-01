// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// After Release builds of Library and RequestHost, run from the repository root:
// node Experiments/PipelineJS/array-lengths.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
require("./scalar.js");

assert(process.argv[2], "Supply a new output directory.");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const save = (name,data) => {
    const file = path.join(out,name);
    fs.writeFileSync(file,data);
    return file;
};
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const modes = [false,true];
const wire = doc => Buffer.from(JSON.stringify(doc));
function dotnet(args,input = "") {
    const p = spawnSync("dotnet",args,{input});
    if (p.error) throw p.error;
    assert.equal(p.status,0,args.join(" ")+"\n"+p.stderr);
    return p.stdout;
}

const codes = {Overflow:1n,DivisionByZero:2n,Bounds:3n,Contract:4n,InvalidValue:5n};
function compare(name,bytes,rows,scalar=19,body=8) {
    const doc = JSON.parse(bytes);
    assert.equal(doc.schema,"give.scalar.v"+scalar,name);
    assert.equal(doc.body.schema,"monad.computation.v"+body,name);
    const file = save(name+".json",bytes), entry = "Test.main";
    const input = rows.map(([arg],i)=>JSON.stringify({entry,id:String(i),args:[arg]},
        (_,v)=>typeof v==="bigint" ? String(v) : v)+"\n").join("");
    for (const proof of modes) {
        const run = GiveScalar.read(bytes,{proof});
        const replies = dotnet([host,"--serve",file,"--scalar",entry,"--workers","1",
            ...(proof ? [] : ["--checked"])],input).toString().trim().split("\n").map(JSON.parse);
        assert.equal(replies.length,rows.length);
        for (const [i,[arg,want]] of rows.entries()) {
            const label = name+" proof="+proof+" row="+i;
            const {id,failure,value} = replies[i];
            const error = typeof want==="string";
            assert.deepEqual({id,failure,value},{id:String(i),failure:error ? want : null,
                value:error ? null : String(want)},label);
            if (error) assert.throws(()=>run(arg),{code:codes[want]},label);
            else assert.equal(run(arg),want,label);
        }
    }
    console.log("PASS",name,rows.length,"rows, checked and guided .NET and both JS modes");
    return doc;
}

// Hand-authored plans cover lengths that a source program cannot construct.
const arg = (type="int",literal=0) => ({form:"argument",name:"Parameter",type,literal});
const int = literal => ({form:"constant",name:"Const",literal});
const op = (name,...inputs) => ({name,inputs});
function graph(items) {
    const steps = items.map((a,i)=>({activity:{id:i+1,form:"apply",type:"int",inputs:[],
        guards:[],after:[],effect:"pure",resource:null,literal:null,...a},previous:null}));
    return {steps,roots:[steps.length],result:steps.length};
}
function plan(items,step) {
    const entries = [{name:"main",plan:graph(items)}];
    if (step) entries.push({name:"Step",plan:graph(step)});
    return {schema:"give.scalar.v19",body:{schema:"monad.computation.v8",exports:entries}};
}
function reject(doc) {
    for (const proof of modes) assert.throws(()=>GiveScalar.read(wire(doc),{proof}));
}
function wrong(doc,s,b) {
    reject({...doc,schema:"give.scalar.v"+s,body:{...doc.body,schema:"monad.computation.v"+b}});
}

const limit = 1048532n;
const ends = [-2147483648n,-1n,0n,1n,2n,limit-1n,limit,limit+1n,2147483647n];
const pair = [arg("record.Pair.n.int.k.int"),op("Field.0",1),op("Field.1",1)];
for (const name of ["CountAppend","CountReplace"]) {
    const rows = [];
    for (const n of ends) for (const k of ends) {
        const valid = name==="CountAppend" ? n>=0n && n<k && k<=limit : n>=0n && n<=limit;
        const want = !valid ? "InvalidValue" : name==="CountAppend" ? n+1n :
            k<0n || k>=n ? "Bounds" : n;
        rows.push([{type:"Pair",fields:{n,k}},want]);
    }
    const doc = plan([...pair,op(name,2,3)]);
    compare(name,wire(doc),rows);
    for (const [s,b] of [[18,7],[18,8],[19,7],[19,9],[20,8]]) wrong(doc,s,b);
    // An unreachable operation still needs its declared types and labels.
    const dormant = change => plan([arg(),int(0),{...op("Widen",1),type:"long"},
        {...op(name,2,2),guards:[2],...change},{...op("Select",2,4,1),form:"select"}]);
    for (const proof of modes) assert.equal(GiveScalar.read(wire(dormant()),{proof})(42n),42n);
    wrong(dormant(),1,1);
    for (const edit of [{name:name+".int"},{name:"RecordReady",inputs:[1]},{type:"long"},
        {form:"constant"},{literal:0},{effect:"read"},{inputs:[1]},{inputs:[1,2,1]},
        {inputs:[3,1]},{inputs:[1,3]}]) reject(dormant(edit));

    // Both operands are demanded before checking length. An explicit
    // predecessor runs before either operand.
    const prefix = [arg(),int(0),int(-1),op("Div",1,2),op("Require",2,1)];
    for (const [label,operation,code] of [["Second",op(name,3,4),2n],["First",op(name,5,4),4n],
        ["After",{...op(name,4,3),after:[5]},4n]]) {
        const raw = wire(plan([...prefix,operation,op("FailureCode",6)]));
        compare(name+label,raw,[[1n,code]]);
    }
    const recovered = plan([arg(),int(2),int(7),op(name,2,1),op("Recover",4,3)]);
    compare(name+"Recovery",wire(recovered),[[0n,name==="CountAppend" ? 7n : 2n],
        [2n,7n],[3n,name==="CountAppend" ? 3n : 7n]]);
}

// Even a correctly labelled array length plan cannot evaluate an entry gate.
reject(plan([...pair,op("CountAppend",2,3),op("RecordReady",1)]));

const main = [arg(),int(0),op("Iterate.Step",1,2)];
const step = [arg(),arg("int",1),int(2),op("CountAppend",1,3),op("CountReplace",4,2),
    int(0),{...op("Truth",6),type:"bool"},{...op("BlockResult",7,5),type:"iteration.int"}];
const loop = plan(main,step);
compare("Step",wire(loop),[[0n,0n],[1n,1n],[2n,2n],[3n,"InvalidValue"]]);
wrong(loop,12,1);
reject(plan(main,step.map(a=>a.name==="CountReplace" ? {...a,inputs:[4]} : a)));
for (const proof of modes) {
    const run = GiveScalar.read(wire(loop),{proof,maxIterations:2});
    assert.throws(()=>run(3n),/iteration quota exhausted/i);
    assert.equal(run(2n),2n);
}

function source(name,body,rows,...versions) {
    const file = save(name+".gv","namespace Test;\n"+body+"\n");
    save(name+".gv.json",wire({schema:"give.project.v3",source:path.basename(file)}));
    return compare(name,dotnet([compiler,"project-plan",file]),rows,...versions);
}
const prior = source("Integers",`
public int main(int i) { return Count(Append(int[](),i)); }`,[[1n,1n]],17,6);
wrong(prior,19,8);
const range = source("Range",`
public int main(int i) { var s = "A🎸"; return CodePointCount(s[..i]); }`,[[2n,2n],[3n,"Bounds"]],18,7);
wrong(range,19,8);
source("Ordinary",`
private int CountAppend(int a,int b) { return a-b; }
private int CountReplace(int a,int b) { return a+b; }
private int RecordReady(int n) { return n; }
public int main(int n) { return CountAppend(CountReplace(RecordReady(n),1),3); }`,[[0n,-2n],[7n,5n]],1,1);

const row = "private record Row { int first; int second; }\n";
const shape = source("Length",row+`
public int main(int i) {
    var saved = Append(Row[](),Row(1/0,7));
    var next = ReplaceAt(saved,i,Row(2/0,9));
    return if (i < 0) { Count(saved) } else { Count(next) };
}`,[[-1n,1n],[0n,1n],[1n,"Bounds"],[2147483647n,"Bounds"]]);
const names = shape.body.exports[0].plan.steps.map(s=>s.activity.name);
assert(names.includes("CountAppend") && names.includes("CountReplace"));
for (const proof of modes) {
    const run = GiveScalar.read(wire(shape),{proof,chargeColumnBytes:()=>assert.fail("Count read a column")});
    assert.equal(run(0n),1n);
}
// Old construction, replacement index, new construction, then bounds.
// Neither constructor needs its first field to validate the second.
source("Gates",`
private record Cell { int unused; int n; requires Good; }
private bool Good(int unused, int n) { return n>0; }
public int main(int n) {
    var saved = Append(Cell[](),Cell(1/0,n+1));
    var changed = ReplaceAt(saved,12/(n*(n+1)),Cell(2/0,n-1));
    return Count(changed);
}`,[[-1n,"Contract"],[0n,"DivisionByZero"],[1n,"Contract"],[2n,"Bounds"],[4n,1n],[2147483647n,"Overflow"]]);
const mixed = source("Mixed",`
private record Pair { string label; int unused; }
public int main(int n) {
    var rows = Append(Pair[](),Pair("A🎸",1/0));
    return if (n < 0) { Count(rows) } else { CodePointCount(rows[0].label[..n]) };
}`,[[-1n,1n],[0n,0n],[1n,1n],[2n,2n],[3n,"Bounds"]]);
const ops = mixed.body.exports[0].plan.steps.map(s=>s.activity.name);
for (const name of ["CountAppend","ColumnGet.text","CodePointRange"]) assert(ops.includes(name),name);
wrong(mixed,18,7);
