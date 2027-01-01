// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Run from the checkout root with node Experiments/NumericWasmChecks/arrays.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const library = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const model = "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll";
const route = "Demo.main";
const inputs = [-2147483648,-1,0,1,2,3,4,5,2147483647,0];
const errors = [null,"Overflow","DivisionByZero","Bounds","Contract","InvalidValue"];
const fail = code => ({code});
const hash = data => createHash("sha256").update(data).digest("hex");

function invoke(args,input="",refusal) {
    const child = spawnSync("dotnet",args,{input,maxBuffer:16<<20});
    if (child.error) throw child.error;
    const stderr = child.stderr.toString();
    assert.equal(child.status,refusal ? 1 : 0,args.join(" ")+"\n"+stderr);
    if (refusal) {
        assert.equal(child.stdout.length,0);
        assert.match(stderr,refusal);
    } else assert.equal(stderr,"");
    return child.stdout;
}
function source(name,body) {
    const src = file(name+".gv");
    fs.writeFileSync(src,"namespace Demo;\n"+body+"\n");
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(src)}));
    return src;
}
function serve(plan,values,scalar=true) {
    const requests = inputs.map((n,i)=>JSON.stringify({id:String(i),entry:route,args:[String(n)]})).join("\n")+"\n";
    const expected = values.map((v,i)=>({id:String(i),value:v.code ? null :
        typeof v==="bigint" ? String(v) : v instanceof Uint8Array ? Buffer.from(v).toString("base64") : v,
        failure:errors[v.code ?? 0],calls:[],publication:null}));
    const args = [host,"--serve",plan,...(scalar ? ["--scalar",route] : []),"--workers","1"];
    for (const flags of [["--checked"],[]]) {
        const actual = invoke([...args,...flags],requests).toString().trim().split("\n").map(JSON.parse);
        assert.deepEqual(actual,expected,plan+" "+(flags.length ? "checked" : "guided"));
    }
}
function compare(name,raw,values) {
    const plan = file(name+".plan.json");
    fs.writeFileSync(plan,raw);
    serve(plan,values);
    for (const proof of [false,true]) {
        const run = GiveScalar.read(raw,{proof});
        for (const [i,n] of inputs.entries()) {
            const v = values[i], context = name+"("+n+") JS proof="+proof;
            if (v.code) assert.throws(()=>run(BigInt(n)),{code:BigInt(v.code)},context);
            else {
                const actual = run(BigInt(n));
                assert.deepEqual(actual,v,context);
                if (actual instanceof Uint8Array || Array.isArray(actual)) actual.fill(0);
            }
        }
    }
    return plan;
}
function check(name,body,expected,ops,versions=[17,6]) {
    const src = source(name,body);
    const raw = invoke([library,"project-plan",src]);
    const doc = JSON.parse(raw);
    assert.equal(doc.schema,"give.scalar.v"+versions[0]);
    assert.equal(doc.body.schema,"monad.computation.v"+versions[1]);
    assert.deepEqual(doc.body.exports.map(e=>e.name),["main"]);
    const activities = doc.body.exports[0].plan.steps.map(s=>s.activity);
    const names = activities.map(a=>a.name);
    for (const op of ops) assert(names.includes(op),name+" missing "+op);
    assert(!names.some(n=>/^(Iterate|Fold|Call|Invoke)/.test(n)),name+" left a runtime builder");
    const values = inputs.map(expected);
    const plan = compare(name,raw,values);
    console.log("PASS",name,"checked/guided scalar host and both JS modes");
    return {name,doc,plan,activities,values};
}
function wasm({name,plan,values}) {
    const dir = file(name+"-wasm");
    invoke([library,"compile-plan","--target","cil,wasm",plan,dir]);
    const raw = fs.readFileSync(path.join(dir,"GiveNumeric.wasm"));
    const api = JSON.parse(fs.readFileSync(path.join(dir,"api.json")));
    assert.equal(api.planSha256,hash(fs.readFileSync(plan)));
    assert.equal(api.wasmSha256,hash(raw));
    const mod = new WebAssembly.Module(raw);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{kind:"function",name:"run"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const [i,n] of inputs.entries()) {
        const v = values[i];
        assert.deepEqual(run(BigInt(n)),v.code ? [v.code,0n] : [0,v],name+" Wasm "+n);
    }
    console.log("PASS",name,"direct Wasm");
}

// Independent array bytes. The inline literal has no transport header.
function window(port,data,count) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const shape = digest("owned-tree-le.v1","scalar",port);
    const type = digest("collection-le.v1","Array",shape,"");
    const size = Buffer.alloc(4);
    size.writeInt32LE(count);
    return Buffer.concat([Buffer.from("GIVECOL1"),Buffer.from(type,"hex"),size,data]);
}
function integerCells(...numbers) {
    const data = Buffer.alloc(4*numbers.length);
    numbers.forEach((n,i)=>data.writeInt32LE(n,4*i));
    return window("int",data,numbers.length);
}
function constant(example,expected) {
    const cells = example.activities.filter(a=>a.name==="Bytes");
    assert(cells.length>0);
    for (const a of cells) assert.deepEqual(Buffer.from(a.bytes,"base64"),expected,example.name);
    assert(!example.activities.some(a=>/^Column(Append|Set)/.test(a.name)));
}

for (const p of ["Library","RequestHost","ModelLanguage/Tool"])
    invoke(["build","Experiments/"+p,"-c","Release","-m:2","-nr:false","-p:NuGetAudit=false","-v:q"]);

const series = `
public record Series<T> { T[] values; }
public Series<T> Start<T>() { return Series<T>(T[]()); }
public Series<T> Push<T>(Series<T> xs,T value) {
    return Series<T>(Append(xs.values,value));
}
public T Read<T>(Series<T> xs,int n,T fallback) {
    return if(n<0){fallback}else{if(n<Count(xs.values)){xs.values[n]}else{fallback}};
}
public Series<T> Change<T>(Series<T> xs,int n,T value) {
    return Series<T>(ReplaceAt(xs.values,n,value));
}
`;
const local = series.replaceAll("public ","private ");
const sample = `
private const Series<int> Saved=Push<int>(Start<int>(),7);
public int main(int i){ return Read<int>(Push<int>(Saved,8),i,-1); }
`;
const example = check("Sample",local+sample,n=>[7n,8n][n] ?? -1n,
    ["ColumnCount.int","ColumnGet.int","ColumnAppend.int"]);
wasm(example);
const base = local+`
private const Series<int> A=Push<int>(Start<int>(),-2147483648);
private const Series<int> B=Push<int>(Push<int>(A,7),7);
private const Series<int> Saved=Change<int>(B,2,2147483647);
`;
const cells = [-2147483648n,7n,2147483647n];
const frozen = check("Built",base+`
public int main(int n){return Saved.values[n];}
`,n=>cells[n] ?? fail(3),["ColumnGet.int"]);
constant(frozen,integerCells(...cells.map(Number)));
wasm(frozen);
const closed = check("Folded",base+`
private const int Chosen=Read<int>(Saved,1,1/0);
public int main(int n){return if(n<0){Chosen}else{n};}
`,n=>n<0 ? 7n : BigInt(n),[],[1,1]);
assert(!closed.activities.some(a=>a.name==="Bytes" || a.name.startsWith("Column")));
wasm(closed);

const fromEnd = check("FromEnd",base+`
public int main(int n){return Saved.values[^n];}
`,n=>cells[3-n] ?? fail(3),["ColumnGet.int"]);
wasm(fromEnd);
const lazy = check("LazyMiss",base+`
public int main(int n){return Read<int>(Saved,n,1/0);}
`,n=>cells[n] ?? fail(2),["ColumnGet.int"]);
wasm(lazy);
const retained = check("Retained",local+`
private const Series<int> Saved=Push<int>(Push<int>(Start<int>(),11),22);
public int main(int n){
    var updated=Change<int>(Saved,n,99);
    return Read<int>(updated,0,0)*10000+Read<int>(updated,1,0)*100+Read<int>(Saved,0,0);
}
`,n=>[992211n,119911n][n] ?? fail(3),["ColumnSet.int","ColumnGet.int"]);
wasm(retained);
const selected = check("Duplicates",local.replaceAll("Series","Shelf").replaceAll("values","items").replaceAll("Push","Store")+`
private const Shelf<int> Pair=Store<int>(Store<int>(Start<int>(),5),5);
public int main(int n){
    var next=if(n==Read<int>(Pair,1,0)){Pair}else{Store<int>(Pair,n)};
    return Read<int>(next,2,-8);
}
`,n=>n===5 ? -8n : BigInt(n),["ColumnAppend.int","ColumnCount.int","ColumnGet.int"]);

// The selected length decides whether row 2 exists.
wasm(selected);

const rate = `
private record Rate {int cents; string currency; requires Valid;}
private bool Valid(int cents,string currency){return cents>0;}
`;
check("Validation",local+rate+`
private const Series<Rate> Rates=Push<Rate>(Start<Rate>(),Rate(7,"USD"));
public string main(int n){
    var updated=Push<Rate>(Rates,Rate(n,"€"));
    return Read<Rate>(updated,1,Rate(0,"unused")).currency;
}
`,n=>n<=0 ? fail(4) : "€",["ColumnGet.text","ColumnAppend.text","CountAppend","CountReplace"],[19,8]);
check("Previous",local+rate+`
private const Series<Rate> Rates=Push<Rate>(Start<Rate>(),Rate(7,"USD"));
public int main(int n){
    var updated=Change<Rate>(Rates,0,Rate(n,"€"));
    return Read<Rate>(updated,0,Rate(0,"unused")).cents-Read<Rate>(Rates,0,Rate(0,"unused")).cents;
}
`,n=>n<=0 ? fail(4) : BigInt(n-7),["ColumnSet.int","ColumnGet.int","CountReplace"],[19,8]);
function bad(name,body,pattern) {
    invoke([library,"project-plan",source(name,body)],"",pattern);
}
bad("BadConst",local+rate+`
private const Series<Rate> Invalid=Push<Rate>(Start<Rate>(),Rate(-1,"USD"));
public int main(int n){return Count(Invalid.values);}
`,/GV2015:.*Contract/);
bad("BadIndex",local+`
private const Series<int> Invalid=Change<int>(Start<int>(),0,5);
public int main(int n){return Count(Invalid.values);}
`,/GV2015:.*Bounds/);
bad("Jagged","public int main(int n){var xs=int[][]();return n;}",/GV2030:/);
bad("WrongType",'public int main(int n){return Count(Append(int[](),"bad"));}',/Expected an element of type int/);

// One constant cell and one appended at runtime. Both use the same typed
// window. Index zero repeats at the end to detect a mutated literal.
for (const [port,left,right,x,y] of [
    ["sbyte","-128","127",-128n,127n],["byte","255","0",255n,0n],
    ["short","-32768","32767",-32768n,32767n],["ushort","65535","513",65535n,513n],
    ["int","-2147483648","2147483647",-2147483648n,2147483647n],
    ["uint","4294967295U","0U",4294967295n,0n],
    ["long","-9223372036854775808","9223372036854775807L",-(1n<<63n),(1n<<63n)-1n],
    ["ulong","18446744073709551615UL","0UL",(1n<<64n)-1n,0n],
    ["bool","false","true",false,true],["bit","1","0",1n,0n],
    ["char","'🦋'","'é'","🦋","é"],["text",'"é"','"é"',"e\u0301","é"],
    ["bytes",'Utf8("雪")','Byte(255)',new TextEncoder().encode("雪"),Uint8Array.of(255)],
    ["lines",'SplitLines("a\\nβ")','SplitLines("é")',["a","β"],["é"]]
]) {
    const typed = check("Typed_"+port,`
private const ${port}[] Saved=Append(${port}[](),${left});
public ${port} main(int n){
    var items=Append(Saved,${right});
    return items[n];
}
`,n=>n===0 ? x : n===1 ? y : fail(3),["ColumnAppend."+port,"ColumnGet."+port]);
    assert.equal(typed.activities.filter(a=>a.name==="ColumnAppend."+port).length,1);
    const literal = typed.activities.find(a=>a.name==="Bytes" && Buffer.from(a.bytes,"base64").length >= 44);
    assert(literal,port+" missing constant column");
    assert.deepEqual(Buffer.from(literal.bytes,"base64").subarray(0,44),window(port,Buffer.alloc(0),1));
}

// Reuse the actual compiler graph. Invalid operation and document tags fail
// admission, while an invalid opaque literal faults only when inspected.
function tampering({doc}) {
    for (const [name,edit] of [
        ["OldOuter",d=>d.schema="give.scalar.v16"],
        ["OldInner",d=>d.body.schema="monad.computation.v5"],
        ["BadPort",d=>d.body.exports[0].plan.steps.find(s=>s.activity.name==="ColumnGet.int").activity.name="ColumnGet.uint"]
    ]) {
        const d = structuredClone(doc);
        edit(d);
        const raw = Buffer.from(JSON.stringify(d));
        for (const proof of [false,true]) assert.throws(()=>GiveScalar.read(raw,{proof}));
        const f = file(name+".json");
        fs.writeFileSync(f,raw);
        invoke([host,"--serve",f,"--scalar",route],"",/./);
    }
    const broken = structuredClone(doc);
    for (const {activity:a} of broken.body.exports[0].plan.steps) if (a.name==="Bytes") {
        const bytes = Buffer.from(a.bytes,"base64");
        bytes[8] ^= 1;
        a.bytes = bytes.toString("base64");
    }
    const values = inputs.map(()=>fail(5));
    const plan = compare("CorruptHeader",Buffer.from(JSON.stringify(broken)),values);
    wasm({name:"CorruptHeader",plan,values});
}

function profiles(pkg,values) {
    const doc = JSON.parse(pkg);
    assert.equal(doc.schema,"give.entries.v15");
    assert.deepEqual(doc.exports,[route]);
    assert(doc.bodies.some(body=>body.schema==="monad.computation.v6"));
    const original = file("Service.json");
    fs.writeFileSync(original,pkg);
    serve(original,values,false);
    const listing = file("Service.gasm"), binary = file("Service.gmb"), round = file("Decoded.json");
    invoke([model,"columns",original,listing]);
    const text = fs.readFileSync(listing,"utf8");
    assert.match(text,/^give\.model\.0 checked\.columns\.1\n/);
    assert.match(text,/column\.get\.i32/);
    invoke([model,"columns",listing,binary]);
    const raw = fs.readFileSync(binary);
    assert.deepEqual([...raw.subarray(0,5)],[71,77,76,0,15]);
    invoke([model,"columns",binary,round]);
    assert.equal(fs.readFileSync(round,"utf8").trim(),pkg.toString().trim());
    serve(round,values,false);
    raw[4]=14;
    fs.writeFileSync(file("Old.gmb"),raw);
    fs.writeFileSync(file("Old.gasm"),text.replace("checked.columns.1","checked.lines.1"));
    fs.writeFileSync(file("Old.json"),pkg.toString().replace("give.entries.v15","give.entries.v14"));
    const denied = file("Denied.json");
    for (const [profile,input] of [["lines",original],["columns",file("Old.gmb")],
        ["columns",file("Old.gasm")],["columns",file("Old.json")]]) {
        invoke([model,profile,input,denied],"",/give model:/);
        assert(!fs.existsSync(denied));
    }
}
tampering(frozen);
const templates = file("Storage.gv");
fs.writeFileSync(templates,"namespace Storage;\n"+series);
const client = source("Client","import Storage;\n"+sample);
profiles(invoke([library,"package","--entry",route,templates,client]),example.values);
console.log("PASS source arrays, constants, immutable updates, faults, typed storage and model profiles");
