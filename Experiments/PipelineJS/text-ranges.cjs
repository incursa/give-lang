// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the root after Release builds of Library and RequestHost:
// node Experiments/PipelineJS/text-ranges.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
require("./scalar.js");

const wire = doc => Buffer.from(JSON.stringify(doc));
const modes = [false, true];
function reject(doc) {
    for (const proof of modes) assert.throws(() => GiveScalar.read(wire(doc), {proof}));
}
function labels(doc, scalar, computation) {
    return {...doc, schema:"give.scalar.v"+scalar, body:{...doc.body, schema:"monad.computation.v"+computation}};
}
function plan(activities, scalar = 18, computation = 7) {
    const steps = activities.map((a,i) => ({activity:{id:i+1, form:"apply", inputs:[], guards:[], after:[],
        effect:"pure", resource:null, literal:null, ...a}, previous:null}));
    const result = steps.length;
    return labels({body:{exports:[{name:"main", plan:{steps, roots:[result], result}}]}}, scalar, computation);
}
const text = {form:"argument", name:"Parameter", type:"text", literal:0};
const int = literal => ({form:"constant", name:"Const", type:"int", literal});
const range = {name:"CodePointRange", type:"text", inputs:[1,2,3]};
const count = {name:"CodePointCount", type:"int", inputs:[1]};
const legacy = plan([text,count], 3,1);
// A never-selected invalid range still chooses the schema and must type-check.
const dormant = (edit = {}) => plan([text,int(0),int(-1),{...range,guards:[2],...edit},
    {form:"select", name:"Select", type:"text", inputs:[2,4,1]}]);
for (const proof of modes) {
    assert.equal(GiveScalar.read(wire(legacy), {proof})("A🦋"), 2n);
    const run = GiveScalar.read(wire(dormant()), {proof});
    assert.equal(run("A🦋"), "A🦋");
    assert.throws(() => run("\ud800"), /UTF-16/);
    // The end operand faults before bounds are checked, despite the negative start.
    const competing = plan([text,int(-1),int(0),{name:"Div",type:"int",inputs:[2,3]},
        {...range,inputs:[1,2,4]}, {name:"FailureCode",type:"int",inputs:[5]}]);
    assert.equal(GiveScalar.read(wire(competing), {proof})(""), 2n);
}
reject(labels(legacy,18,7));
for (const [s,b] of [[17,6],[17,7],[18,6],[18,1],[18,8],[19,7]]) reject(labels(dormant(),s,b));
for (const change of [{name:"CodepointRange"},{form:"select"},{effect:"read"},{literal:0},{type:"int"},
    {inputs:[1,2]},{inputs:[1,2,3,2]},{inputs:[2,2,3]},{inputs:[1,1,3]},{inputs:[1,2,1]}])
    reject(dormant(change));

const query = (s,lo,hi) => ({type:"Query",fields:{s,lo:BigInt(lo),hi:BigInt(hi)}});
const bounds = {failure:"Bounds",code:3n}, div = {failure:"DivisionByZero",code:2n};
const rows = [];
for (const s of ["","🦋","\uFEFFA🎸e\u0301\0\r\n","👩‍💻é\u{10ffff}"]) {
    const points = [...s];
    for (let lo = -1; lo <= points.length+1; lo++)
        for (let hi = -1; hi <= points.length+1; hi++)
            rows.push([query(s,lo,hi), lo < 0 || hi < lo || hi > points.length ? bounds : points.slice(lo,hi).join("")]);
}
rows.push([query("a",-2147483648,1),bounds], [query("a",0,2147483647),bounds]);

assert(process.argv[2], "Supply a new output directory.");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
function dotnet(args, input = "") {
    const p = spawnSync("dotnet", args, {input,encoding:"utf8"});
    if (p.error) throw p.error;
    assert.equal(p.status,0,args.join(" ")+"\n"+p.stderr+p.stdout);
    return p.stdout;
}
function check(name,source,cases,scalar = 18,computation = 7) {
    const file = path.join(out,name+".gv"), planFile = file+".plan.json";
    fs.writeFileSync(file,"namespace Demo;\n"+source+"\n");
    fs.writeFileSync(file+".json",wire({schema:"give.project.v3",source:path.basename(file)}));
    const bytes = Buffer.from(dotnet([compiler,"project-plan",file]));
    fs.writeFileSync(planFile,bytes);
    const doc = JSON.parse(bytes);
    assert.equal(doc.schema,"give.scalar.v"+scalar);
    assert.equal(doc.body.schema,"monad.computation.v"+computation);
    const entry = "Demo.main";
    const input = cases.map(([arg],i) => JSON.stringify({id:String(i),entry,args:[arg]},
        (_,v) => typeof v === "bigint" ? String(v) : v)+"\n").join("");
    for (const proof of modes) {
        const run = GiveScalar.read(bytes,{proof});
        const output = dotnet([host,"--serve",planFile,"--scalar",entry,"--workers","1",...(proof ? [] : ["--checked"])],input);
        const replies = output.trim().split("\n").map(JSON.parse);
        assert.equal(replies.length,cases.length);
        for (const [i,[arg,want]] of cases.entries()) {
            const label = name+" proof="+proof+" row="+i;
            const {id,value,failure} = replies[i];
            assert.deepEqual({id,value,failure},{id:String(i),value:want.failure ? null : want,failure:want.failure ?? null},label);
            if (want.failure) assert.throws(() => run(arg), {code:want.code},label);
            else assert.equal(run(arg),want,label);
        }
    }
    console.log(name,doc.schema,doc.body.schema,cases.length,"rows passed in both modes of .NET and JS");
    return doc;
}

const slice = check("Slice",`
private record Query { string s; int lo; int hi; }
public string main(Query q) { return q.s[q.lo..q.hi]; }`,rows);
for (const proof of modes) {
    const run = GiveScalar.read(wire(slice),{proof});
    const count = 1 << 19, s = "🦋".repeat(count);
    assert.equal(run(query(s,count-1,count)),"🦋");
    assert.throws(() => run(query(s,count,count+1)),{code:3n});
    assert.throws(() => run(query(s+"a",0,0)),/UTF-16/);
}
check("TrimEnds",`public string main(string s) { return s[1..^1]; }`,
    [["",bounds],["🦋",bounds],["🍎a",""],["🎸🍎e\u0301🦋","🍎e\u0301"]]);
check("Suffix",`public string main(int n) { var s = "A🎸"; return s[^n..]; }`,
    [[-2147483648n,bounds],[-1n,bounds],[0n,""],[1n,"🎸"],[2n,"A🎸"],[3n,bounds],[2147483647n,bounds]]);
check("Prefix",`public string main(int n) { var s = "A🎸"; return Recover(s[..^n],"miss"); }`,
    [[-2147483648n,"miss"],[0n,"A🎸"],[1n,"A"],[2n,""],[3n,"miss"]]);
check("Guard",`public string main(int n) {
    var s = "A🎸B";
    return if (n < 0) { "skip" } else { s[(n-1)..(3/n)] };
}`,[[-2147483648n,"skip"],[0n,div],[1n,"A🎸B"],[2n,""],[3n,bounds]]);
const loop = check("Drop",`public string main(int n) {
    var s = "A🎸é";
    for (var i = 0; i < n; i++) { s = s[1..]; }
    return s;
}`,[[0n,"A🎸é"],[1n,"🎸é"],[2n,"é"],[3n,"\u0301"],[4n,""],[5n,bounds]]);
const has = (e,name) => e.plan.steps.some(s => s.activity.name === name);
assert.deepEqual(loop.body.exports.map(e => has(e,"CodePointRange")),[false,true]);
reject(labels(loop,11,3));
const malformedStep = JSON.parse(wire(loop));
malformedStep.body.exports[1].plan.steps.find(s => s.activity.name === "CodePointRange").activity.inputs.pop();
reject(malformedStep);
for (const proof of modes) {
    const run = GiveScalar.read(wire(loop),{proof,maxIterations:1});
    assert.throws(() => run(2n),/iteration quota exhausted/i);
    assert.equal(run(1n),"🎸é");
}
const mixed = check("Both",`private const int[] Index = Append(int[](),1);
public string main(int i) { var s = "🍎🦋"; return Recover(s[Index[i]..], "miss"); }`,
    [[0n,"🦋"],[1n,"miss"]]);
assert(has(mixed.body.exports[0],"ColumnGet.int"));
reject(labels(mixed,17,6));
const columns = check("WithoutRange",`private const int[] Index = Append(int[](),1);
public string main(int i) { return Recover(CodePoint(Index[i]), "miss"); }`,
    [[0n,"\u0001"],[1n,"miss"]],17,6);
reject(labels(columns,18,7));
check("Earlier",`public string main(int n) { return if(n < 0) { "🦋" } else { "ok" }; }`,
    [[-1n,"🦋"],[0n,"ok"]],9,3);

// A count followed by a full walk is at most two passes, regardless of
// where surrogate pairs fall. Observe decoding, never a machine time limit.
const line = "a".repeat(59) + "€𝄞e\u0301📐";
const walk = check("Walk", "public string main(string s) {\n" +
    "    var total = 0;\n    var end = CodePointCount(s);\n" +
    "    for (var i=0; i<end; i++) {total += Length(s[i..(i+1)]);}\n" +
    "    return FormatInt(total);\n}",
    ["", "🎸", line, line.repeat(33), line.repeat(4)+"z"].map(s => [s, String(s.length)]));
for (const proof of modes) {
    const run = GiveScalar.read(wire(walk),{proof});
    const first = GiveScalar.read(wire(slice),{proof});
    const input = line.repeat(128), original = String.prototype.codePointAt;
    const count = [...input].length;
    let scanned = 0;
    try {
        String.prototype.codePointAt = function (i) {
            if (this === input) scanned++;
            return original.call(this,i);
        };
        assert.equal(first(query(input,0,1)), "a");
        assert.equal(scanned, 1);
        for (let pass = 0; pass < 2; ++pass) {
            scanned = 0;
            assert.equal(run(input), String(input.length));
            // At each 64th scalar the existing offset resolves the end directly.
            assert.equal(scanned, 2 * count - Math.floor(count / 64));
        }
    } finally { String.prototype.codePointAt = original; }
    assert.throws(() => run("\ud800"), /UTF-16/);
}
console.log("Scalar positions start fresh in each invocation and reuse the visited prefix.");

// The compiler and JS evaluator must see the same ordinary library and
// saved cases, including a doubly consumed range and a skipped bad index.
const {createHash} = require("node:crypto");
const cursorDir = "Experiments/TypesBcl/ScalarText";
const moduleFile = path.join(out, "cursor.json");
const cursorDoc = dotnet([compiler, "pack", "Give.Text", cursorDir+"/Cursor.gv"]);
fs.writeFileSync(moduleFile, cursorDoc);
const field = cursorDir+"/checks/FirstField.gv";
const cursorPlan = Buffer.from(dotnet([compiler, "link", moduleFile,
    createHash("sha256").update(cursorDoc).digest("hex"), field]));
const logFile = "examples/text/FieldLog.gv";
const logPlan = Buffer.from(dotnet([compiler, "project-plan", logFile]));
const saved = path => JSON.parse(fs.readFileSync(path+".tests.json")).cases;
const dual = check("SharedSlice", "public string main(string s) {\n" +
    "    var part = s[1..3];\n" +
    "    return part + FormatInt(Length(part));\n}",
    [["",bounds],["x📐a", "📐a3"],["𝄞🎸📐", "🎸📐4"]]);
assert(dual.body.exports.some(e => has(e,"CodePointRange")));
const twice = check("Twice", "public string main(string s) { return s + s; }",
    [["", ""], ["📐", "📐📐"]], 1, 1);
for (const proof of modes) {
    const firstField = GiveScalar.read(cursorPlan, {proof});
    for (const {input, value} of saved(field)) assert.equal(firstField(input), BigInt(value));
    const log = GiveScalar.read(logPlan, {proof});
    for (const {input, value} of saved(logFile)) assert.equal(log(input), value);
    const double = GiveScalar.read(wire(twice), {proof});
    const top = "📐".repeat(1 << 18);
    assert.equal(double(top), top + top);
    assert.throws(() => double(top + "x"), {code:5n});
    assert.throws(() => double("\ud800"), /UTF-16/);

    // No repeated calls into the validating external text adapter, even
    // when a string crosses an iteration boundary thousands of times.
    const adapter = globalThis.applyText;
    let joins = 0;
    try {
        globalThis.applyText = (op, ...args) => {
            if (op === "Concat") ++joins;
            return adapter(op, ...args);
        };
        const write = GiveScalar.read(logPlan, {proof});
        const input = "a📐 b".repeat(1024);
        let offset = 0;
        const lines = [];
        for (const c of input) {
            if (c !== " ") lines.push("[" + offset + "] " + c + "\n");
            offset += c.length;
        }
        assert.equal(write(input), lines.join(""));
        assert.equal(joins, 0);
    } finally { globalThis.applyText = adapter; }
}
console.log("Cursor, shared slices, checked append limits and field construction passed.");
