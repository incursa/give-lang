// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root: node Experiments/NumericWasmChecks/collections.cjs NEW_DIRECTORY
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
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const inputs = [-2147483648,-1,0,1,2,3,4,2147483537,2147483617,2147483645,2147483647,1];
const errors = [null,"Overflow","DivisionByZero","Bounds","Contract","InvalidValue"];
const fail = fault => ({fault});
const integer = n => n > 2147483647 || n < -2147483648 ? fail(1) : BigInt(n);
const lines = rows => rows.join("\n")+"\n";
const requests = lines(inputs.map((n,i)=>JSON.stringify({id:String(i),entry:"Demo.main",args:[String(n)]})));

function invoke(command,args,input="",refusal) {
    const child = spawnSync(command,args,{input});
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
    const file = path.join(out,name+".gv");
    fs.writeFileSync(file,"namespace Demo;\n"+body+"\n");
    fs.writeFileSync(file+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(file)}));
    return file;
}

function evaluate(name,body,expected,refusal) {
    const src = source(name,body);
    const bytes = invoke("dotnet",[compiler,"project-plan",src]);
    const file = path.join(out,name+".plan.json");
    fs.writeFileSync(file,bytes);
    assert.deepEqual(JSON.parse(bytes).body.exports.map(e=>e.name),["main"]);
    const values = inputs.map(expected);
    const replies = values.map((value,i)=>({id:String(i),value:value.fault ? null : value,
        failure:errors[value.fault ?? 0],calls:[],publication:null}));
    const wire = JSON.parse(JSON.stringify(replies,(_,v)=>typeof v==="bigint" ? String(v) : v));
    for (const proof of [false,true]) {
        const flags = proof ? [] : ["--checked"];
        const output = invoke("dotnet",[host,"--serve",file,"--scalar","Demo.main","--workers","1",...flags],requests);
        assert.deepEqual(output.toString().trim().split("\n").map(JSON.parse),wire,name+" host proof="+proof);
        const run = GiveScalar.read(bytes,{proof});
        for (const [i,n] of inputs.entries()) {
            const value = values[i], where = name+"("+n+") JS proof="+proof;
            if (value.fault) assert.throws(()=>run(BigInt(n)),{code:BigInt(value.fault)},where);
            else assert.deepEqual(run(BigInt(n)),value,where);
        }
    }

    const dir = path.join(out,name+"-numeric");
    invoke("dotnet",[compiler,"compile-plan","--target","cil,wasm",file,dir],"",refusal);
    if (refusal) {
        assert(!fs.existsSync(dir));
        console.log("PASS",name,"scalar modes, expected numeric refusal",refusal.source);
        return;
    }
    const wasm = fs.readFileSync(path.join(dir,"GiveNumeric.wasm"));
    const api = JSON.parse(fs.readFileSync(path.join(dir,"api.json")));
    assert.deepEqual(api.leaves,["int"]);
    assert.equal(api.output,"int");
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.wasmSha256,hash(wasm));
    assert.equal(api.assemblySha256,hash(fs.readFileSync(path.join(dir,"GiveNumeric.dll"))));
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    const rows = values.map(v=>v.fault ? [v.fault,0n] : [0,v]);
    for (const [i,n] of inputs.entries())
        assert.deepEqual(run(BigInt(n)),rows[i],name+"("+n+") Wasm");

    // Execute the same emitted CIL via the stock local JIT host. The plan
    // interpreter would not detect a disagreement in the compiled assembly.
    const jit = path.join(out,name+"-jit");
    invoke("./give",["publish",file,"jit",jit]);
    assert.equal(hash(fs.readFileSync(path.join(jit,"GiveNumeric.dll"))),api.assemblySha256);
    const actual = invoke("dotnet",[path.join(jit,"GiveApp.dll")],lines(inputs));
    assert.equal(actual.toString(),lines(rows.map(row=>row.join(","))),name+" CIL");
    console.log("PASS",name,inputs.length,"rows, checked and guided CLI + JS, emitted CIL and Wasm");
    return {bytes,wasm,assembly:api.assemblySha256};
}

for (const project of ["Library","RequestHost"])
    invoke("dotnet",["build","Experiments/"+project,"-c","Release","-m:2","-nr:false","-p:NuGetAudit=false","-v:q"]);

const slots = "private record Slots<T> { T a; T b; T c; T d; }\n";
const methods = slots+`
private T At<T>(Slots<T> items,int i,T fallback) {
    return if(i==0){items.a}else{if(i==1){items.b}else{if(i==2){items.c}else{if(i==3){items.d}else{fallback}}}};
}
private Slots<T> With<T>(Slots<T> items,int i,T value) {
    return Slots<T>(if(i==0){value}else{items.a}, if(i==1){value}else{items.b},
                    if(i==2){value}else{items.c}, if(i==3){value}else{items.d});
}
`;
const base = "private const Slots<int> Base=Slots<int>(11,22,33,44);\n";
const update = methods+base+`
public int main(int n) {
    var changed=With<int>(Base,n,99);
    return At<int>(changed,n,7)*100+At<int>(Base,n,8);
}`;
const edited = n => [9911n,9922n,9933n,9944n][n] ?? 708n;
const concrete = evaluate("Concrete",update.replaceAll("<T>","").replaceAll("<int>","").replace(/\bT\b/g,"int"),edited);
const generic = evaluate("Generic",update,edited);
assert.deepEqual(generic.bytes,concrete.bytes);
assert.deepEqual(generic.wasm,concrete.wasm);
assert.equal(generic.assembly,concrete.assembly);

evaluate("Choice",slots+`
private T Identity<T>(T value){return (value);}
private T Choose<T>(bool ok,T yes,T no){return if(ok){yes}else{no};}
private const Slots<int> Base=Identity<Slots<int>>(Slots<int>(11,22,33,44));
public int main(int n){
    var other=Slots<int>(n,1/0,88,7);
    var result=Choose<Slots<int>>(n>0,other,Base);
    return result.a+Base.b;
}`,n=>integer((n>0?n:11)+22));

// Constants demand the full product, while an unselected field or fallback
// stays dormant. Selecting the same fault at run time yields status 2.
evaluate("Initializer",methods+base+`
private const Slots<int> Changed=With<int>(Base,2,77);
private const int Pick=At<int>(Changed,2,1/0);
private const int Old=At<int>(Base,2,1/0);
public int main(int n){return Pick+Old+n;}
`,n=>integer(110+n));
const bad = source("BadInitializer",methods+base+`
private const Slots<int> Changed=With<int>(Base,2,1/0);
public int main(int n){return Changed.a;}`);
invoke("dotnet",[compiler,"project-plan",bad],"",/GV2015:.*DivisionByZero/);
evaluate("Lazy",methods+base+`
private const Slots<int> Same=With<int>(Base,4,1/0);
public int main(int n){var item=With<int>(Same,n,1/0);return At<int>(item,2,99);}
`,n=>n===2 ? fail(2) : 33n);

evaluate("Rate",methods+`
private record Rate {int cents; int spare; requires Valid;}
private bool Valid(int cents,int spare){return cents>0;}
public int main(int n){
    var original=Slots<Rate>(Rate(1,1/0),Rate(2,0),Rate(3,0),Rate(4,0));
    var changed=With<Rate>(original,1,Rate(n,1/0));
    return At<Rate>(changed,1,Rate(0,0)).cents+original.b.cents;
}`,n=>n<=0 ? fail(4) : integer(n+2));
evaluate("Nested",methods+`
public int main(int n){
    var row=Slots<int>(10,20,30,40);
    var rows=Slots<Slots<int>>(row,row,row,row);
    var changed=With<Slots<int>>(rows,1,With<int>(row,2,n));
    return At<Slots<int>>(changed,1,row).c+rows.b.c;
}`,n=>integer(n+30));

// Different names, width and type parameters across a forwarding edge.
evaluate("Rack",`
private record Rack<U>{U left; U mid; U right;}
private X Fetch<X>(Rack<X> x,int i,X other){
    return if(i==0){x.left}else{if(i==1){x.mid}else{if(i==2){x.right}else{other}}};
}
private Rack<X> Replace<X>(Rack<X> x,int i,X v){
    return Rack<X>(if(i==0){v}else{x.left},if(i==1){v}else{x.mid},if(i==2){v}else{x.right});
}
private A Get<A>(bool ok,Rack<A> x,int i,A other){
    return if(ok){Fetch<A>((x),i,other)}else{other};
}
private const Rack<int> Base=Replace<int>(Rack<int>(11,22,33),1,44);
public int main(int n){return Get<int>(n>=0,Base,n,55);}
`,n=>[11n,44n,33n][n] ?? 55n);

// A private application cannot escape through a public signature. Text and
// published records reach scalar execution before the numeric target refuses.
const exposed = source("Exposed",slots+"public Slots<int> main(int n){return Slots<int>(0,1,2,n);}");
invoke("dotnet",[compiler,"project-plan",exposed],"",/GV4011:/);

evaluate("Text",methods+`
public string main(int n){
    var original=Slots<string>("left","right","up","down");
    var changed=With<string>(original,1,"new");
    return At<string>(changed,n,"other");
}`,n=>["left","new","up","down"][n] ?? "other",/GV3010:.*cannot lower Text \(text\)/);

evaluate("Report",methods+base+`
public record Report{int prior;int changed;int again;}
public Report main(int n){
    var item=With<int>(Base,n,99);
    return Report(Base.b,item.b,Base.b);
}`,n=>({type:"Report",fields:{prior:22n,changed:n===1?99n:22n,again:22n}}),
    /GV3010:.*cannot lower PublishRecord \(record\.Report\./);
console.log("PASS matching concrete plan, CIL and Wasm, immutable updates, GV2015 constant fault and GV4011 private result");
