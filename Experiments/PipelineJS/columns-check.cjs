// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/columns-check.cjs [NEW_BROWSER_PAGE.html]
const assert = require("node:assert/strict");
const fs = require("node:fs");
const {createHash} = require("node:crypto");
require("./scalar.js");

const arg = (type, literal = 0) => ({form:"argument", name:"Parameter", type, literal});
const int = literal => ({form:"constant", name:"Const", type:"int", literal});
const bytes = b => ({form:"constant", name:"Bytes", type:"bytes", bytes:b.toString("base64")});
const op = (name, type, ...inputs) => ({form:name === "Select" ? "select" : "apply", name, type, inputs});
function graph(items) {
    const steps = items.map((a,i) => ({activity:{id:i+1, form:a.form, name:a.name, type:a.type,
        inputs:[], guards:[], after:[], effect:"pure", resource:null, literal:null, ...a}, previous:null}));
    return {steps, roots:[steps.length], result:steps.length};
}
function doc(items, step, scalar = 17, computation = 6) {
    const entries = [{name:"main", plan:graph(items)}];
    if (step) entries.push({name:"Step", plan:graph(step)});
    return {schema:"give.scalar.v"+scalar, body:{schema:"monad.computation.v"+computation, exports:entries}};
}
const wire = d => Buffer.from(JSON.stringify(d)+"\n");
const both = (d,test) => {
    for (const proof of [false,true]) {
        const raw = wire(d), run = GiveScalar.read(raw,{proof});
        raw.fill(0);
        test(run);
    }
};
const reject = d => {
    for (const proof of [false,true]) assert.throws(()=>GiveScalar.read(wire(d),{proof}));
};
const cat = (...parts) => Buffer.concat(parts);
const octets = (...v) => Buffer.from(v);
function word(n) {
    const b = Buffer.alloc(4);
    b.writeInt32LE(n);
    return b;
}
const leaf = value => cat(word(Buffer.byteLength(value)),Buffer.from(value));
const lines = items => leaf(cat(...items.map(leaf)));
function digest(...parts) {
    return createHash("sha256").update(["give.frozen.type.v1",...parts].join("\0")).digest();
}
function header(port,count,kind = "Array") {
    const id = digest("owned-tree-le.v1","scalar",port).toString("hex");
    return cat(Buffer.from("GIVECOL1"),digest("collection-le.v1",kind,id,""),word(count));
}
const column = (p,...cells) => cat(header(p,cells.length),...cells);
const sample = ["","\uFEFFabc","e\u0301","é","🦋","x\r\n\0y"];

// Independent cell bytes and host values. Run this same corpus in a browser
// with scalar.js alone. No collections reader, text host or Web Crypto.
const vectors = [
    ["sbyte","-128",octets(128),octets(127)],["byte","255",octets(255),octets(0)],
    ["short","-32768",octets(0,128),octets(255,127)],["ushort","65535",octets(255,255),octets(1,2)],
    ["int","-2147483648",word(-2147483648),word(2147483647)],["uint","4294967295",word(-1),word(513)],
    ["long","-9223372036854775808",cat(word(0),word(-2147483648)),cat(word(-1),word(2147483647))],
    ["ulong","18446744073709551615",Buffer.alloc(8,255),cat(word(1),word(2))],
    ["bit","1",octets(1),octets(0)],["bool",true,octets(1),octets(0)],
    ["char","\u{10ffff}",word(0x10ffff),word(0x1f680)],
    ["text",sample.join(""),leaf(sample.join("")),leaf("")],
    ["bytes",[0,128,255],leaf(octets(0,128,255)),leaf(octets(1))],
    ["lines",sample,lines(sample),lines([""])]
];
const cases = vectors.map(([p,value,x,y]) => {
    const before = column(p,y,y,y), base = [arg(p),bytes(before),int(1)];
    const plans = [
        doc([arg("bytes"),op("ColumnCount."+p,"int",1)]),
        doc([arg("bytes"),int(1),op("ColumnGet."+p,p,1,2)]),
        doc([arg(p),bytes(column(p)),op("ColumnAppend."+p,"bytes",2,1)]),
        doc([...base,op("ColumnSet."+p,"bytes",2,3,1)]),
        doc([arg("bytes"),int(-2147483648),op("ColumnGet."+p,p,1,2)])
    ];
    return [p,value,plans,Array.from(column(p,x)),Array.from(column(p,y,x,y))];
});
function probe(cases) {
    const check = ok => { if (!ok) throw Error("Column vector mismatch"); };
    const same = (a,b) => a.length === b.length && a.every((v,i)=>v === b[i]);
    for (const [p,v,plans,one,three] of cases) for (const proof of [false,true]) {
        const [count,get,append,set,bad] = plans.map(d =>
            GiveScalar.read(new TextEncoder().encode(JSON.stringify(d)),{proof}));
        const value = p === "bytes" ? Uint8Array.from(v) : ["bool","char","text","lines"].includes(p) ? v : BigInt(v);
        const x = append(value), y = set(value);
        check(same(x,one) && same(y,three) && count(x) === 1n && count(y) === 3n);
        const read = get(y);
        if (typeof value === "object") {
            check(same(read,value) && read !== value);
            read.fill(9);
            check(same(get(y),value) && same(y,three));
        } else check(read === value);
        let bounds, invalid;
        try { bad(y); } catch (e) { bounds = e.code; }
        y[8] ^= 1;
        try { count(y); } catch (e) { invalid = e.code; }
        x.fill(0);
        check(bounds === 3n && invalid === 5n && same(append(value),one) && same(set(value),three));
    }
}
probe(cases);
if (process.argv[2]) {
    const source = fs.readFileSync(require.resolve("./scalar.js"),"utf8");
    fs.writeFileSync(process.argv[2],`<!doctype html><meta charset="utf-8"><body>pending<script>${source}
(${probe})(${JSON.stringify(cases)});
document.body.textContent="PASS 14 column domains in both modes";</script></body>`,{flag:"wx"});
}

const count = p => op("ColumnCount."+p,"int",1);
const get = p => op("ColumnGet."+p,p,1,2);
const plain = [arg("bytes"),count("int")];
const rawInt = column("int",word(7));
const empty = column("int");
const fault = (run,input,code) => assert.throws(()=>run(input),e=>e.code === code);
both(doc(plain),run=>{
    assert.equal(run(empty),0n);
    assert.equal(run(cat(octets(1),rawInt,octets(2)).subarray(1,-1)),1n);
    for (const bad of [Buffer.alloc(0),Buffer.alloc(43),Buffer.alloc(44),header("int",0,"Set"),
        header("int",0,"Map"),column("uint",word(7)),header("int",-1),header("int",1048577),
        cat(header("int",1),octets(1,2,3)),cat(rawInt,octets(0))]) fault(run,bad,5n);
});

// A bad suffix wins over an otherwise valid prefix and over an invalid index.
for (const [p,bad] of [
    ["bool",column("bool",octets(1),octets(2))],["bit",column("bit",octets(0),octets(255))],
    ...[-1,0xd800,0xdfff,0x110000].map(n=>["char",column("char",word(97),word(n))]),
    ["bytes",column("bytes",leaf(octets()),word(-1))],["bytes",column("bytes",leaf(octets()),word(5))],
    ...[[0xc0,0x80],[0xed,0xa0,0x80],[0xf0,0x90]].map(x=>["text",column("text",leaf(""),leaf(Buffer.from(x)))]),
    ...[word(-1),octets(0),word(10),leaf(octets(255)),Buffer.alloc(4*65537),
        cat(leaf(octets(0xc3)),leaf(octets(0xa9)))].map(x=>["lines",column("lines",lines([]),leaf(x))])
]) {
    both(doc([arg("bytes"),count(p)]),run=>fault(run,bad,5n));
    for (const n of [0,-1]) both(doc([arg("bytes"),int(n),get(p)]),run=>fault(run,bad,5n));
}
for (const n of [-2147483648,-1,0,1,2147483647]) {
    for (const operation of [get("int"),op("ColumnSet.int","bytes",1,2,2)]) {
        both(doc([arg("bytes"),int(n),operation]),run=>{
            fault(run,empty,3n);
            if (n !== 0) fault(run,rawInt,3n);
            fault(run,Buffer.alloc(0),5n);
        });
    }
}

// Admission checks operation shape independently of reachability.
for (const name of ["ColumnGet","ColumnGet.","ColumnGet.INT","ColumnGet.int.more","ColumnGet.view",
    "ColumnGet.int\0","ColumnGet.int\n","columnGet.int","ColumnAdd.int","ColumnGet.bool"])
    reject(doc([arg("bytes"),int(0),{...op(name,"int",1,2),guards:[2]},int(0)]));
for (const change of [{literal:0},{effect:"write"},{resource:"x"},{form:"constant"},{type:"uint"},
    {inputs:[1,1]},{inputs:[2,1]},{inputs:[1]},{inputs:[1,2,2]},{bytes:""}])
    reject(doc([arg("bytes"),int(0),{...get("int"),...change},int(0)]));
for (const bad of [op("ColumnCount.int","int",1,2),op("ColumnAppend.long","bytes",1,2),
    op("ColumnSet.int","bytes",1,2,1),op("ColumnSet.int","int",1,2,2)])
    reject(doc([arg("bytes"),int(0),bad]));
const view = [arg("bytes"),int(1),int(rawInt.length),op("Slice","view",1,2,3)];
reject(doc([...view,op("ColumnCount.int","int",4)]));
both(doc([...view,op("Retain","bytes",4),op("ColumnCount.int","int",5)]),run=>
    assert.equal(run(cat(octets(9),rawInt)),1n));

// Ordinary Bytes retains v15 even when it happens to be an empty array.
// The older Lines representation is still v16. A surviving op alone selects v17.
const literal = bytes(empty);
const oldLines = {...bytes(word(0)),name:"Lines",type:"lines"};
both(doc([literal],null,15,4),run=>assert.deepEqual(run(),Uint8Array.from(empty)));
both(doc([oldLines],null,16,5),run=>assert.deepEqual(run(),[""]));
for (const old of [literal,oldLines,int(0)]) reject(doc([old]));
for (const [v,c] of [[15,4],[16,5],[16,6],[17,5],[17,4],[18,6],[17,7]])
    reject(doc(plain,null,v,c));
const dormant = [arg("int"),bytes(Buffer.alloc(1)),{...op("ColumnCount.int","int",2),guards:[1]},
    int(7),op("Select","int",1,3,4)];
reject(doc(dormant,null,15,4));
both(doc(dormant),run=>{ assert.equal(run(0n),7n); fault(run,1n,5n); });
both(doc([arg("bytes"),int(-1),get("int"),op("FailureCode","int",3)]),run=>{
    assert.equal(run(rawInt),3n);
    assert.equal(run(empty.subarray(1)),5n);
});
both(doc([arg("bytes"),int(0),get("int"),int(99),op("Recover","int",3,4)]),run=>{
    assert.equal(run(rawInt),7n);
    assert.equal(run(empty),99n);
    assert.equal(run(Buffer.alloc(0)),99n);
});
// An operand or an after edge faults before even a malformed column is read.
const div = [arg("bytes"),int(0),op("Div","int",2,2)];
for (const last of [op("ColumnGet.int","int",1,3),op("ColumnSet.int","bytes",1,2,3),
    op("ColumnAppend.int","bytes",1,3),{...count("int"),after:[3]}])
    both(doc([...div,last]),run=>fault(run,Buffer.alloc(1),2n));

for (const terminal of ["IterationResult","BlockResult"]) {
    const main = [arg("int"),int(7),bytes(rawInt),op("Iterate.Step","int",1,2,3)];
    const step = [arg("int"),arg("int",1),arg("bytes",2),op("ColumnGet.int","int",3,2),
        op("Recover","int",4,2),op("Truth","bool",2),op(terminal,"iteration.int",6,5)];
    both(doc(main,step),run=>{
        assert.equal(run(0n),7n);
        assert.equal(run(1n),7n);
        assert.equal(run(2n),1n);
    });
    reject(doc(main,step,15,4));
    reject(doc(main,step,17,4));
    const wrong = step.slice();
    wrong[3] = op("ColumnGet.uint","int",3,2);
    reject(doc(main,wrong));
}
const fold = [int(2),literal,op("Fold.Step","bytes",1,2)];
const step = [arg("bytes"),arg("int",1),op("ColumnAppend.int","bytes",1,2)];
both(doc(fold,step),run=>assert.deepEqual(run(),Uint8Array.from(column("int",word(0),word(1)))));
reject(doc(fold,step,15,4));

// Aliases through an owned record, option or result cannot expose the stored cells.
const b = column("bytes",leaf(octets(1,2,3)));
const source = [bytes(b),int(0),get("bytes")];
for (const tail of [[int(1),op("PublishOption","option.bytes",4,3)],
    [int(0),op("PublishResult","result.bytes",4,3)]]) both(doc([...source,...tail]),run=>{
    run().value.fill(0);
    assert.deepEqual(run().value,Uint8Array.of(1,2,3));
});
const pair = "record.Pair.before.bytes.after.bytes.copy.bytes";
both(doc([arg("bytes"),int(0),int(13),op("ColumnSet.int","bytes",1,2,3),
    op("PublishRecord",pair,1,4,1)]),run=>{
    const input = Buffer.from(rawInt);
    const {before,after,copy} = run(input).fields;
    assert.deepEqual(after,Uint8Array.from(column("int",word(13))));
    input.fill(1);
    before.fill(2);
    after.fill(3);
    assert.deepEqual(copy,Uint8Array.from(rawInt));
});
const MiB = 1 << 20;
const full = cat(header("byte",MiB-44),Buffer.alloc(MiB-44,7));
both(doc([arg("bytes"),count("byte")]),run=>assert.equal(run(full),BigInt(MiB-44)));
const zero = {form:"constant",name:"Const",type:"byte",literal:0};
both(doc([arg("bytes"),zero,op("ColumnAppend.byte","bytes",1,2)]),run=>fault(run,full,5n));
both(doc([arg("bytes"),int(0),zero,op("ColumnSet.byte","bytes",1,2,3)]),run=>{
    const changed = run(full);
    assert.equal(changed.length,MiB);
    assert.equal(changed[44],0);
    assert.equal(full[44],7);
});
for (const p of ["text","bytes","lines"]) {
    const value = n => p === "text" ? "x".repeat(n) : p === "bytes" ? Buffer.alloc(n) : ["x".repeat(n-4)];
    both(doc([arg(p),bytes(column(p)),op("ColumnAppend."+p,"bytes",2,1)]),run=>{
        assert.equal(run(value(MiB-48)).length,MiB);
        fault(run,value(MiB-47),5n);
        if (p === "text") fault(run,"é".repeat(MiB/2),5n);
        if (p === "lines") assert.equal(run(Array(65536).fill("")).length,48+4*65536);
    });
}
// Match the storage meter at the boundaries. Recovery must never absorb a
// host stop, including a fault previously obtained from another program.
assert.throws(()=>GiveScalar.read(wire(doc(plain)),{chargeColumnBytes:3}));
for (const proof of [false,true]) {
    const charges = [];
    const run = d => GiveScalar.read(wire(d),{proof,chargeColumnBytes:n=>charges.push(n)});
    const checked = run(doc([...plain,int(1),op("Add","int",2,3)]));
    assert.deepEqual(checked.checks,[]);
    assert.equal(checked(rawInt),2n);
    assert.deepEqual(charges.splice(0),[48]);
    const lazy = run(doc(dormant));
    assert.equal(lazy(0n),7n);
    assert.deepEqual(charges,[]);
    const list = run(doc([arg("lines"),bytes(column("lines")),op("ColumnAppend.lines","bytes",2,1)]));
    const data = list(["","é","🦋"]);
    assert.deepEqual(charges.splice(0),[44,12,2,4,66]);
    assert.deepEqual(run(doc([arg("bytes"),int(0),get("lines")]))(data),["","é","🦋"]);
    assert.deepEqual(charges.splice(0),[66,18]);
    const update = run(doc([arg("bytes"),int(0),bytes(octets(2)),op("ColumnSet.bytes","bytes",1,2,3)]));
    assert.deepEqual(update(b),Uint8Array.from(column("bytes",leaf(octets(2)))));
    assert.deepEqual(charges.splice(0),[51,1,49]);
    run(doc(fold,step))();
    assert.deepEqual(charges.splice(0),[44,48,48,52]);
    let previous;
    try { checked(Buffer.alloc(44)); } catch (e) { previous = e; }
    assert.equal(previous.code,5n);
    assert.deepEqual(charges.splice(0),[44]);
    for (const stop of [previous,new RangeError("host stop")]) {
        const fail = {proof,chargeColumnBytes(){ throw stop; }};
        const recover = doc([...plain,int(9),op("Recover","int",2,3)]);
        assert.throws(()=>GiveScalar.read(wire(recover),fail)(rawInt),e=>e===stop);
        const attempt = doc([...fold,op("FailureCode","int",3)],step);
        assert.throws(()=>GiveScalar.read(wire(attempt),fail)(),e=>e===stop);
    }
    const input = Buffer.from(rawInt);
    const read = GiveScalar.read(wire(doc([arg("bytes"),int(0),get("int")])),
        {proof,chargeColumnBytes(){ input.fill(0); }});
    assert.equal(read(input),7n);
}
console.log("PASS v17/v6 columns in both proof modes, 14 domains, validation, lazy steps, recovery, isolation and limits");
