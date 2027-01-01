// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/dictionary.cjs NEW_DIRECTORY [--aot]
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
require("../PipelineJS/scalar.js");

const native = process.argv[3] === "--aot";
assert.equal(process.argv.length, native ? 4 : 3, "expected NEW_DIRECTORY [--aot]");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const library = "examples/collections/Dictionary.gv";
const template = fs.readFileSync(library,"utf8");
assert.match(template,/^namespace Collections;/m);
const local = template.replace(/^namespace Collections;/m,"").replace(/^public /gm,"private ");
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const model = "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll";
const hash = b => createHash("sha256").update(b).digest("hex");
const write = (name,data) => { const dst=file(name); fs.writeFileSync(dst,data); return dst; };
function invoke(args,input="",refusal) {
    const p = spawnSync("dotnet",args,{input,maxBuffer:32<<20});
    if (p.error) throw p.error;
    assert.equal(p.status,refusal ? 1 : 0,args.join(" ")+"\n"+p.stderr+"\n"+p.stdout.toString().slice(0,800));
    if (refusal) {
        assert.equal(p.stdout.length,0);
        assert.match(p.stderr.toString(),refusal);
    } else assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
function build(project,...args) {
    invoke(["build","Experiments/"+project,"-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",...args]);
}
function source(name,body) {
    const src = write(name+".gv","namespace Probe;\n"+body+"\n");
    write(name+".gv.json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    return src;
}
const failure = code => ({code});
const names = [null,"Overflow","DivisionByZero","Bounds","Contract","InvalidValue"];
const wire = x => typeof x==="bigint" ? String(x) : x instanceof Uint8Array ? Buffer.from(x).toString("base64") : x;
function serve(plan,rows,scalar) {
    const request = rows.map(([entry,k],i)=>JSON.stringify({id:String(i),entry:"Probe."+entry,args:[wire(k)]})).join("\n")+"\n";
    const expected = rows.map(([,,v],i)=>({id:String(i),value:v.code ? null : wire(v),
        failure:names[v.code ?? 0],calls:[],publication:null}));
    for (const flags of [["--checked"],[]]) {
        const args = [host,"--serve",plan,...(scalar ? ["--scalar","Probe.main"] : []),"--workers","1",...flags];
        const actual = invoke(args,request).toString().trim().split("\n").map(JSON.parse);
        assert.equal(actual.length,rows.length);
        actual.forEach((v,i)=>assert.deepEqual(v,expected[i],plan+" "+rows[i][0]+"("+wire(rows[i][1])+") "+flags));
    }
}
function scalar(name,definitions,signature,body,examples) {
    const src = source(name,local+definitions+"\npublic "+signature.replace("@","main")+"{"+body+"}");
    return inspect(name,invoke([compiler,"project-plan",src]),examples);
}
function inspect(name,data,examples) {
    const plan = write(name+".plan.json",data);
    const doc = JSON.parse(data);
    assert.equal(doc.schema,"give.scalar.v17");
    assert.equal(doc.body.schema,"monad.computation.v6");
    const steps = doc.body.exports.flatMap(e=>e.plan.steps.map(s=>s.activity));
    serve(plan,examples.map(([k,v])=>["main",k,v]),true);
    for (const proof of [false,true]) {
        const run = GiveScalar.read(data,{proof});
        for (const [k,v] of examples) {
            const context = name+"("+wire(k)+") JS proof="+proof;
            if (v.code) assert.throws(()=>run(k),{code:BigInt(v.code)},context);
            else {
                const actual = run(k);
                assert.deepEqual(actual,v,context);
                if (actual instanceof Uint8Array || Array.isArray(actual)) {
                    actual.fill(0);
                    assert.deepEqual(run(k),v,context+" detached");
                }
            }
        }
    }
    console.log(name,"rows",examples.length,"plan bytes",data.length,"slots",steps.length);
    return {name,plan,data,steps,examples};
}

// Check the two fully built columns against independent cell bytes. Repeated
// reads may repeat the literal, never the construction algorithm.
function column(port,width,cells) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const type = digest("collection-le.v1","Array",digest("owned-tree-le.v1","scalar",port),"");
    const b = Buffer.alloc(44+cells.length*width);
    b.write("GIVECOL1");
    b.write(type,8,"hex");
    b.writeInt32LE(cells.length,40);
    cells.forEach((v,i)=>{
        const at=44+i*width;
        if (width===8) b.writeBigInt64LE(v,at);
        else b.writeInt32LE(Number(v),at);
    });
    return b.toString("base64");
}
function numeric({name,plan,data,steps,examples},key,value,expected,edits=[]) {
    assert.deepEqual(steps.filter(a=>/^Column(Append|Set)\./.test(a.name)).map(a=>a.name),edits);
    assert.deepEqual(new Set(steps.filter(a=>a.name==="Bytes").map(a=>a.bytes)),new Set(expected));
    const dir = file(name+"-kernel");
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,dir]);
    const read = f=>fs.readFileSync(path.join(dir,f));
    const api = JSON.parse(read("api.json")), dll = read("GiveNumeric.dll"), wasm = read("GiveNumeric.wasm");
    assert.equal(api.planSha256,hash(data));
    assert.equal(api.assemblySha256,hash(dll));
    assert.equal(api.wasmSha256,hash(wasm));
    assert.deepEqual(api.leaves,[key]);
    assert.equal(api.output,value);
    assert.equal(api.schema,key==="char" ? "give.numeric.v2" : "give.numeric.v1");
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const rows = examples.map(([k,v])=>[key==="char" ? BigInt(k.codePointAt(0)) : k,v.code ? v.code : 0,v.code ? 0n : v]);
    for (const k of key==="char" ? [-1n,0xd800n,0x110000n] : [-2147483649n,2147483648n])
        rows.push([k,5,0n]);
    for (const [k,code,v] of rows) assert.deepEqual(run(k),[code,v],name+" Wasm "+k);

    // Bind the existing numeric host to the emitted assembly with both ABI
    // cells signed. Build locally and keep all outputs under the test folder.
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const app = file(name+"-app");
    build("NumericHost","-p:KernelDir="+dir,"--artifacts-path",file(name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),hash(dll));
    const input = rows.map(([k])=>k+"\n").join("");
    const expectedLines = rows.map(([,s,v])=>s+","+v+"\n").join("");
    const result = invoke([path.join(app,"GiveApp.dll")],input);
    assert.equal(result.toString(),expectedLines,name+" CIL");
    if (native && edits.length) {
        const output = file(name+"-native");
        const publish = spawnSync("./give",["publish",plan,"aot",output],{encoding:"utf8",timeout:240000});
        if (publish.error) throw publish.error;
        assert.equal(publish.status,0,name+" publish\n"+publish.stdout+publish.stderr);
        assert.deepEqual(JSON.parse(fs.readFileSync(path.join(output,"api.json"))),api,name+" AOT metadata");
        assert.ok(!fs.readdirSync(output).some(p=>p.endsWith(".dll")),name+" AOT dependencies");
        const host = spawnSync(path.join(output,"GiveApp"),[],{input,encoding:"utf8",timeout:60000});
        if (host.error) throw host.error;
        assert.equal(host.status,0,host.stderr);
        assert.equal(host.stdout,expectedLines,name+" Native AOT");
        console.log("PASS Native AOT",name,rows.length,"ABI rows");
    }
    console.log(name,api.schema,"CLR bytes",dll.length,"Wasm bytes",wasm.length,"ABI rows",rows.length);
}
function packageCheck(name,definitions,operations) {
    const src = source(name,"import Collections;\n"+definitions+"\n"+operations.map(([entry,sig,body])=>
        "public "+sig.replace("@",entry)+"{"+body+"}").join("\n"));
    const pkg = invoke([compiler,"package",library,src]);
    const pinned = invoke([compiler,"package","--module",modulePath,pin,src]);
    assert.deepEqual(pinned,pkg,name+" source and sealed imports");
    const original = write(name+".json",pkg);
    const doc = JSON.parse(pkg);
    assert.equal(doc.schema,"give.entries.v15");
    assert(doc.bodies.some(b=>b.schema==="monad.computation.v6"));
    assert.deepEqual(doc.exports.slice().sort(),operations.map(([entry])=>"Probe."+entry).sort());
    const rows = operations.flatMap(([entry,,,examples])=>examples.map(([k,v])=>[entry,k,v]));
    serve(original,rows,false);
    const listing=file(name+".gasm"), compact=file(name+".gmb"), decoded=file(name+".decoded.json");
    const second=file(name+".again.gmb"), text=file(name+".again.gasm");
    invoke([model,"columns",original,listing]);
    invoke([model,"columns",listing,compact]);
    invoke([model,"columns",compact,decoded]);
    invoke([model,"columns",decoded,second]);
    invoke([model,"columns",second,text]);
    assert.deepEqual(fs.readFileSync(text),fs.readFileSync(listing));
    assert.deepEqual(fs.readFileSync(second),fs.readFileSync(compact));
    assert.equal(fs.readFileSync(decoded,"utf8").trimEnd(),pkg.toString().trimEnd());
    serve(decoded,rows,false);
    const gasm=fs.readFileSync(listing,"utf8"), gmb=fs.readFileSync(compact);
    assert.match(gasm,/^give\.model\.0 checked\.columns\.1\n/);
    assert.match(gasm,/column\.get\./);
    assert.deepEqual([...gmb.subarray(0,5)],[71,77,76,0,15]);
    const slots=doc.bodies.flatMap(b=>b.exports).reduce((sum,e)=>sum+e.plan.steps.length,0);
    console.log(name,"rows",rows.length,"slots",slots,"package bytes",pkg.length,"compact bytes",gmb.length);
    if (name==="Character") {
        invoke([compiler,"package","--module",modulePath,"0".repeat(64),src],"",/SHA-256/);
        gmb[4]=14;
        const denied=file("Denied.json");
        for (const [profile,input] of [["bytes",original],["lines",original],
            ["columns",write("Old.gmb",gmb)],
            ["columns",write("Old.gasm",gasm.replace("checked.columns.1","checked.lines.1"))],
            ["columns",write("Old.json",pkg.toString().replace("give.entries.v15","give.entries.v14"))],
            ["columns",write("OldBody.json",pkg.toString().replace("monad.computation.v6","monad.computation.v5"))]]) {
            invoke([model,profile,input,denied],"",/give model:/);
            assert(!fs.existsSync(denied));
        }
    }
}

for (const p of ["Library","RequestHost","ModelLanguage/Tool"]) build(p);
const packed = invoke([compiler,"pack","Collections",library]);
assert.equal(JSON.parse(packed).schema,"give.module.v15");
const modulePath = write("Collections.json",packed), pin = hash(packed);
console.log("Collections module SHA-256",pin);
const chars = `
private const Dictionary<char,int> StartSet = Add<char,int>(Empty<char,int>(),'A',0);
private const Dictionary<char,int> Saved = Add<char,int>(
    Add<char,int>(StartSet,'🚆',-2147483648),'é',2147483647);
`;
const keys = ["A","🚆","é"];
const values = [0n,-2147483648n,2147483647n];
const saved = [column("char",4,keys.map(c=>c.codePointAt(0))),column("int",4,values)];
const appends = ["ColumnAppend.char","ColumnAppend.int"];
const queries = ["A","a","🚆","🚀","é","e","\0","\u{10ffff}","A"];
const byKey = fn=>queries.map(k=>[k,fn(keys.indexOf(k))]);
const byPosition = xs=>[-2147483648n,-1n,0n,1n,2n,3n,2147483647n].map(n=>[n,xs[Number(n)] ?? failure(3)]);
const charCases = [
    ["Lookup","int @(char k)","return GetOr<char,int>(Saved,k,-9);",byKey(i=>values[i] ?? -9n)],
    ["Membership","bool @(char k)","return ContainsKey<char,int>(Saved,k);",byKey(i=>i>=0)],
    ["Position","int @(char k)","return Find<char,int>(Saved,k);",byKey(i=>BigInt(i))],
    ["Key","char @(int i)","return KeyAt<char,int>(Saved,i);",byPosition(keys)],
    ["Value","int @(int i)","return ValueAt<char,int>(Saved,i);",byPosition(values)],
    ["Insert","int @(char k)",`
        var changed=Add<char,int>(Saved,k,42);
        var last=Size<char,int>(changed)-1;
        return if(KeyAt<char,int>(changed,last)==k){ValueAt<char,int>(changed,last)}else{-1};`,
        byKey(i=>i<0 ? 42n : failure(4))],
    ["Update","int @(char k)",`
        var changed=Replace<char,int>(Saved,k,42);
        return if(GetOr<char,int>(changed,k,-1)==42){GetOr<char,int>(Saved,k,-1)}else{13};`,
        byKey(i=>i<0 ? failure(4) : values[i])],
    ["Lazy","int @(char k)","return GetOr<char,int>(Saved,k,1/0);",byKey(i=>values[i] ?? failure(2))]
];
const ints = `
private const Dictionary<int,long> Saved = Add<int,long>(
    Add<int,long>(Add<int,long>(Empty<int,long>(),0,0L),2147483647,9223372036854775807L),
    -2147483648,-9223372036854775808);
`;
const intKeys = [0n,2147483647n,-2147483648n];
const longValues = [0n,(1n<<63n)-1n,-(1n<<63n)];
const longCases = [["Wide","long @(int k)","return GetOr<int,long>(Saved,k,-7L);",
    [...intKeys,-1n,42n,0n].map(k=>[k,longValues[intKeys.indexOf(k)] ?? -7n])]];
const owned = `
private const Dictionary<string,bytes> Saved = Add<string,bytes>(
    Add<string,bytes>(Empty<string,bytes>(),"é",Utf8("雪")),"é",Byte(0));
`;
const utf8 = new TextEncoder();
const ownedCases = [["Data","bytes @(string k)","return GetOr<string,bytes>(Saved,k,Byte(255));",
    [["é",utf8.encode("雪")],["e\u0301",Uint8Array.of(0)],["E",Uint8Array.of(255)],["é",utf8.encode("雪")]]]];

for (const [group,defs,operations] of [["Character",chars,charCases],["Integer",ints,longCases],["Owned",owned,ownedCases]]) {
    for (const [entry,sig,body,rows] of operations) {
        const built=scalar(entry,defs,sig,body,rows);
        if (["Lookup","Lazy","Update","Insert"].includes(entry)) numeric(built,"char","int",saved,
            entry==="Update" ? ["ColumnSet.int"] : entry==="Insert" ? appends : []);
        if (entry==="Wide") numeric(built,"int","long",[
            column("int",4,intKeys),column("long",8,longValues)]);
        if (entry==="Update") {
            // The last lookup reads the original keys through another call
            // to the same loop. Equal lengths alone cannot justify sharing.
            const doc = JSON.parse(built.data);
            const steps = doc.body.exports[0].plan.steps.map(s=>s.activity);
            const calls = steps.filter(a=>a.name.startsWith("Iterate."));
            assert.equal(calls.length,3);
            assert.equal(new Set(calls.map(a=>a.name)).size,1);
            const last = steps[calls.at(-1).inputs.at(-1)-1];
            assert.equal(last.bytes,column("char",4,keys.map(c=>c.codePointAt(0))));
            last.bytes = column("char",4,[66,keys[1].codePointAt(0),keys[2].codePointAt(0)]);
            refuse(inspect("DifferentKeys",Buffer.from(JSON.stringify(doc)),[["A",-1n],["🚆",values[1]]]));
        }
        if (entry==="Data") refuse(built);
    }
    packageCheck(group,defs,operations);
}
function refuse({name,plan}) {
    const target = file(name+"-unsupported");
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,target],"",/GV3010:/);
    assert(!fs.existsSync(target));
}

// Duplicate keys fail before the new value is demanded. Size needs just
// the keys, but a selected value read must demand the append before bounds.
const faults = scalar("InsertFaults",chars,"int @(char k)",`
    var changed = Add<char,int>(Saved,k,1/0);
    return if (k=='?') { Size<char,int>(changed) } else { ValueAt<char,int>(changed,4) };`,
    [["A",failure(4)],["🚆",failure(4)],["?",4n],["🚀",failure(2)],["?",4n]]);
numeric(faults,"char","int",saved,appends);

// A hidden byte consumer or a port change on an edited column invalidates
// numeric lowering even if ordinary execution selects a different path.
for (const [op,answer] of [["ByteCount",60n],["ColumnCount.int",failure(5)]]) {
    const doc = JSON.parse(faults.data);
    const steps = doc.body.exports[0].plan.steps.map(s=>s.activity);
    const size = steps.find(a=>a.name==="ColumnCount.char" && a.guards.length);
    size.name = op;
    refuse(inspect("Hidden"+op,Buffer.from(JSON.stringify(doc)),[["A",failure(4)],["?",answer],["🚀",failure(2)]]));
}
// The duplicate check and the post-insert lookup share one step. Its
// two callers must read the original and updated keys respectively.
const lookup = scalar("EditedKeys",chars,"int @(char k)",`
    var changed = Add<char,int>(Saved,k,17);
    return GetOr<char,int>(changed,k,-9);`,byKey(i=>i<0 ? 17n : failure(4)));
const callers = lookup.steps.filter(a=>a.name.startsWith("Iterate."));
assert.equal(callers.length,2);
assert.equal(callers[0].name,callers[1].name);
assert.notEqual(callers[0].inputs.at(-1),callers[1].inputs.at(-1));
numeric(lookup,"char","int",saved,appends);

// A third, guarded caller shares the step but has different base bytes.
const foreign = scalar("ForeignCaller",chars+`
    private const Dictionary<char,int> Other = Add<char,int>(Empty<char,int>(),'🚀',1);`,
    "int @(char k)",`
    var changed = Add<char,int>(Saved,k,17);
    return if (k=='🚀') { Find<char,int>(Other,k) } else { GetOr<char,int>(changed,k,-9) };`,
    [["🚀",0n],["A",failure(4)],["?",17n]]);
assert.equal(foreign.steps.filter(a=>a.name===callers[0].name).length,3);
refuse(foreign);

// Both lengths are reachable. The second append fits exactly on the
// short path. On the long path it must either stay dormant or fail.
const seed = scalar("CharLengths","private const char[] Seed = Append(char[](),'A');","int @(char k)",`
    var old = Seed;
    var x = if (k=='A') { old } else { Append(old,k) };
    var z = ReplaceAt(x,Count(x)-1,'🎸');
    var y = Append(z,k);
    return if (k=='B') { Count(x) } else { if (y[^1]==k && y[^2]=='🎸') { Count(y) } else { -1 } };`,
    [["A",2n],["B",2n],["🚀",3n],["\u{10ffff}",3n],["A",2n]]);
const edits = ["ColumnAppend.char","ColumnSet.char","ColumnAppend.char"];
numeric(seed,"char","int",[column("char",4,[65])],edits);
const maximum = ((1<<20)-44)/4;
const cap = JSON.parse(seed.data);
const literals = cap.body.exports[0].plan.steps.filter(s=>s.activity.name==="Bytes");
assert.equal(literals.length,1);
const full = column("char",4,Array(maximum-1).fill(65));
literals[0].activity.bytes = full;
numeric(inspect("CharLimit",Buffer.from(JSON.stringify(cap)),[
    ["A",BigInt(maximum)],["B",BigInt(maximum)],["🚀",failure(5)],["A",BigInt(maximum)]
]),"char","int",[full],edits);

// The same library contracts apply in constant initializers. Equality is
// required of a key used by Find, while bytes remain legal as a value.
for (const [name,declaration,reason] of [
    ["Duplicate","Dictionary<char,int> Invalid=Add<char,int>(Saved,'A',1);",/GV2015:.*Contract/],
    ["Missing","Dictionary<char,int> Invalid=Replace<char,int>(Saved,'X',1);",/GV2015:.*Contract/],
    ["BadKey","Dictionary<bytes,int> Invalid=Add<bytes,int>(Empty<bytes,int>(),Byte(1),1);",/GV2089:.*equality/]
]) {
    const src=source(name,"import Collections;\n"+chars+"\nprivate const "+declaration+
        "\npublic int main(int k){return k;}");
    invoke([compiler,"package",library,src],"",reason);
}
console.log("PASS imported dictionary, checked and guided .NET and JS, GML columns, direct CLR and Wasm");
