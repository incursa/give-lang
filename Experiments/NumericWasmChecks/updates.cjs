// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/updates.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll";
const entry = "Test.main";
const hash = b=>createHash("sha256").update(b).digest("hex");
const inputs = [-2147483648,-5,-4,-1,0,1,2,3,2147483647,0];
const errors = [null,"Overflow","DivisionByZero","Bounds","Contract"];
const overflow = {code:1}, division = {code:2}, bounds = {code:3}, contract = {code:4};
function invoke(args,input="",reject) {
    const p = spawnSync("dotnet",args,{input,maxBuffer:16<<20});
    if (p.error) throw p.error;
    assert.equal(p.status,reject ? 1 : 0,args.join(" ")+"\n"+p.stderr+p.stdout.toString().slice(0,800));
    if (reject) {
        assert.equal(p.stdout.length,0);
        assert.match(p.stderr.toString(),reject);
    } else assert.equal(p.stderr.length,0,p.stderr.toString());
    return p.stdout;
}
function build(name,...args) {
    invoke(["build","Experiments/"+name,"-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false",...args]);
}
function source(name,body) {
    const src = path.join(out,name+".gv");
    fs.writeFileSync(src,"namespace Test;\n"+body+"\n");
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:name+".gv"}));
    return src;
}
function readers(name,plan,bytes,expected) {
    const request = [...inputs.map(String),"2147483648",1].map((arg,i)=>
        JSON.stringify({id:String(i),entry,args:[arg]})+"\n").join("");
    for (const flags of [["--checked"],[]]) {
        const output = invoke([host,"--serve",plan,"--scalar",entry,"--workers","1",...flags],request);
        const rows = output.toString().trim().split("\n").map(JSON.parse);
        assert.equal(rows.length,inputs.length+2);
        for (const [i,row] of rows.entries()) {
            const v = expected[i];
            assert.deepEqual([row.id,row.value,row.failure,row.calls,row.publication],
                [String(i),typeof v==="number" ? String(v) : null,
                    v===undefined ? "InvalidRequest" : errors[v.code??0],[],null],name+" .NET "+i+" "+flags);
        }
    }
    for (const proof of [false,true]) {
        const run = GiveScalar.read(bytes,{proof});
        assert.throws(()=>run(1),TypeError);
        assert.throws(()=>run(2147483648n),{code:1n});
        for (const [i,n] of inputs.entries()) {
            const v = expected[i], label = name+" JS proof="+proof+" input="+n;
            if (v.code) assert.throws(()=>run(BigInt(n)),{code:BigInt(v.code)},label);
            else assert.equal(run(BigInt(n)),BigInt(v),label);
        }
    }
}
function deploy(name,plan,bytes,expected) {
    const dir = path.join(out,name+"-kernel");
    invoke([compiler,"compile-plan","--target","cil,wasm",plan,dir]);
    const read = file=>fs.readFileSync(path.join(dir,file));
    const api = JSON.parse(read("api.json")), wasm = read("GiveNumeric.wasm");
    assert.equal(api.schema,"give.numeric.v1");
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,"int");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.assemblySha256,hash(read("GiveNumeric.dll")));
    assert.equal(api.wasmSha256,hash(wasm));
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const rows = inputs.map((n,i)=>[BigInt(n),expected[i].code??0,expected[i].code ? 0n : BigInt(expected[i])]);
    rows.push([-2147483649n,5,0n],[2147483648n,5,0n]);
    for (const [n,status,v] of rows) assert.deepEqual(run(n),[status,v],name+" Wasm "+n);

    // Compile the existing signed int host against the exact emitted DLL.
    fs.writeFileSync(path.join(dir,"PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const app = path.join(out,name+"-app");
    build("NumericHost","-p:KernelDir="+dir,"--artifacts-path",path.join(out,name+"-obj"),"-o",app);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    const actual = invoke([path.join(app,"GiveApp.dll")],rows.map(([n])=>n+"\n").join(""));
    assert.equal(actual.toString(),rows.map(([,s,v])=>s+","+v+"\n").join(""),name+" CLR");
}

// Both spellings must produce ordinary plans admitted by the same readers.
function compare(label,program,expected,version,features) {
    assert.equal(expected.length,inputs.length);
    const results = [];
    for (const marked of [false,true]) {
        const name = label+(marked ? "Marked" : "Plain");
        const src = source(name,program((plain,mut)=>marked ? mut : plain));
        const bytes = invoke([compiler,"project-plan",src]);
        const plan = path.join(out,name+".plan.json");
        fs.writeFileSync(plan,bytes);
        const doc = JSON.parse(bytes);
        assert.equal(doc.schema,"give.scalar.v"+version);
        assert.equal(doc.body.schema,"monad.computation.v"+(version===17 ? 6 : 1));
        assert.deepEqual(doc.body.exports.map(e=>e.name),["main"]);
        const steps = doc.body.exports[0].plan.steps.map(s=>s.activity);
        const names = steps.map(a=>a.name);
        for (const op of features) assert(names.includes(op),name+" missing "+op);
        if (version===17) {
            const windows = steps.filter(a=>a.name==="Bytes");
            assert(windows.length>0);
            for (const a of windows) {
                const b = Buffer.from(a.bytes,"base64");
                assert.equal(b.subarray(0,8).toString(),"GIVECOL1");
                assert.equal(b.length,52);
                assert.deepEqual([40,44,48].map(i=>b.readInt32LE(i)),[2,4,9]);
            }
            assert.deepEqual(names.filter(n=>/^Column(Append|Set)\./.test(n)),
                features.filter(n=>/^Column(Append|Set)\./.test(n)),name+" runtime updates");
        }
        readers(name,plan,bytes,expected);
        deploy(name,plan,bytes,expected);
        results.push(bytes);
    }
    assert(results[0].equals(results[1]),label+" changed the replacement plan");
    console.log(label,"v"+version,"identical plans","CLR and Wasm");
}

build("Library");
build("RequestHost");

// The repeated actual and saved alias both refer to x before either write.
// At int.MaxValue the overflowing update is never observed.
compare("Scalar",choose=>`
${choose("private int Add(int x, int old) { return x + 1 + old; }",
         "private void Add(mut int x, int old) { x = x + 1; x = x + old; }")}
${choose("private int AddTo(int n, int x) { return Add(x,n); }",
         "private void AddTo(int n, mut int x) { Add(mut x,n); }")}
public int main(int n) {
    var x = n;
    var saved = x;
    ${choose("x = AddTo(x,x);","AddTo(x,mut x);")}
    return if (n == 2147483647) { saved } else { x - saved };
}
`,[overflow,-4,-3,0,1,2,3,4,2147483647,1],7,["Add","Sub","Select"]);

compare("Lazy",choose=>`
${choose("private int Adjust(int x, int divisor) { return x / divisor; }",
         "private void Adjust(mut int x, int divisor) { x = x / divisor; }")}
public int main(int n) {
    var x = 42;
    var old = x;
    ${choose("x = Adjust(x,n*(n+1));","Adjust(mut x,n*(n+1));")}
    return if (n < 0) { old } else { x };
}
`,[42,42,42,42,division,21,7,3,overflow,division],1,["Div","Select"]);

compare("Counter",choose=>`
private record Counter {
    int x; int y;
    requires Valid;
    ${choose("operation Counter Bump(int n) { return Counter(self.x+n,self.y+self.x); }",
             "mut operation void Bump(int n) { self = Counter(self.x+n,self.y+self.x); }")}
    ${choose("operation Counter CopyTo(Counter dst) { return Counter(self.x,dst.y); }",
             "operation void CopyTo(mut Counter dst) { dst = Counter(self.x,dst.y); }")}
}
private bool Valid(int x, int y) { return x >= 0 && y > 0; }
private const Counter Initial = Counter(4,7);
public int main(int n) {
    var c = Initial;
    var old = c;
    ${choose("c = c.Bump(n);","mut c.Bump(n);")}
    var dst = Counter(50,60);
    ${choose("dst = c.CopyTo(dst);","c.CopyTo(mut dst);")}
    return dst.x + c.y + old.x + Initial.y + dst.y;
}
`,[contract,contract,82,85,86,87,88,89,overflow,86],7,["Require","Add"]);

const arrays = choose=>`
${choose("private int[] Push(int[] xs, int x) { return Append(xs,x); }",
         "private void Push(mut int[] xs, int x) { xs = Append(xs,x); }")}
${choose("private int[] Put(int n, int[] xs, int x) { return ReplaceAt(xs,n,x); }",
         "private void Put(int n, mut int[] xs, int x) { xs = ReplaceAt(xs,n,x); }")}
private int[] Build() {
    var a = int[]();
    ${choose("a = Push(a,4);","Push(mut a,4);")}
    ${choose("a = Push(a,7);","Push(mut a,7);")}
    ${choose("a = Put(1,a,9);","Put(1,mut a,9);")}
    return a;
}
private const int[] Saved = Build();
`;
compare("Static",choose=>arrays(choose)+"public int main(int n) { return Saved[n]; }",
    [bounds,bounds,bounds,bounds,4,9,bounds,bounds,bounds,4],17,["ColumnGet.int"]);
compare("Append",choose=>arrays(choose)+`
public int main(int n) {
    var x = Saved;
    var old = x;
    ${choose("x = Push(x,5);","Push(mut x,5);")}
    ${choose("x = Put(n,x,x[1]+2);","Put(n,mut x,x[1]+2);")}
    return if (n == -1) { old[0] } else { x[0]+x[1]+x[2]+old[1]+Count(Saved) };
}
`,[bounds,bounds,bounds,4,36,31,35,bounds,bounds,36],17,
    ["ColumnGet.int","ColumnAppend.int","ColumnSet.int"]);
compare("Replace",choose=>arrays(choose)+`
public int main(int n) {
    var x = Saved;
    var old = x;
    ${choose("x = Put(n,x,99);","Put(n,mut x,99);")}
    return if (n == -1) { old[1] } else { x[0]-old[0]+x[1]-Saved[1] };
}
`,[bounds,bounds,bounds,9,95,90,bounds,bounds,bounds,95],17,
    ["ColumnGet.int","ColumnSet.int"]);

// Invalid places and markers must be rejected before emitting a plan, even
// when main would otherwise discard the result.
function reject(name,helper,statement,diagnostic) {
    const src = source(name,helper+"\npublic int main(int n) { "+statement+" return n; }");
    invoke([compiler,"project-plan",src],"",diagnostic);
}
const inc = "private void Inc(mut int x) { x = x + 1; }";
reject("Parameter",inc,"Inc(mut n);",/GV2043:/);
reject("Projection","private record Box { int value; }\n"+inc,"var b = Box(n); Inc(mut b.value);",/GV2100:/);
reject("Expression",inc,"var x = n; var ignored = Inc(mut x);",/GV2100:/);
reject("Position","private void Put(int n, mut int x) { x = n; }","var x = n; Put(mut x,n);",/GV2093:/);
reject("Widen","private void Put(mut long x) { x = 1L; }","var x = n; Put(mut x);",/GV2093:/);
reject("Constant",arrays((_,mut)=>mut),"Push(mut Saved,n);",/GV2043:/);
reject("Receiver",`
private record Box { int value; mut operation void Bump() { self = Box(self.value + 1); } }
private const Box Fixed = Box(7);
`,"mut Fixed.Bump();",/GV2043:/);
console.log("PASS explicit and marked updates, snapshots, validation, checked and guided .NET, JS, CLR and Wasm");
