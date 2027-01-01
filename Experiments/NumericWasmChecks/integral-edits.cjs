// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the root with Release Library and NumericHost built:
// node Experiments/NumericWasmChecks/integral-edits.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const file = name => path.join(out,name);
const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const host = "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll";
const hash = data => createHash("sha256").update(data).digest("hex");
const cli = (...args) => execFileSync("dotnet",[compiler,...args],{maxBuffer:8<<20});
const min = -2147483648, max = 2147483647;

const ports = [
    ["sbyte",1,"-128","127"], ["byte",1,"255","128"],
    ["short",2,"-32768","32767"], ["ushort",2,"65535","32768"],
    ["int",4,"-2147483648","2147483647"], ["uint",4,"4294967295U","2147483648U"],
    ["long",8,"-9223372036854775808","9223372036854775807L"],
    ["ulong",8,"18446744073709551615UL","9223372036854775808UL"],
    ["char",4,"'🦋'","'Z'"]
];

// Captured before widening the editable ports. Both kernels include a
// dynamic join of different lengths and an overwrite of a previous edit.
const pins = {
    int:["f71047ad925c1a152d77cb8d9e7c744fdb1a18dd20c36bbd1dfef35d2b037558",
        "bb9d1167aa73b6e640ac73bc952e358e89e5bd6c50ae4567b1da24ac6583dd2a"],
    char:["a25e3a47b6aa2c94b4ce51c987b6a12e0875f2c5339e590218a6bdc58eab8030",
        "ecfb85c07f43df7360feb1019d8b05f443701b56265e1d391441d1ceefefffce"]
};

function source([port,,left,right]) {
    return `namespace Test;
private const ${port}[] Saved=Append(Append(${port}[](),${left}),${right});
private record Query { int mode; int i; int j; int divisor; ${port} value; }
public ${port} main(Query q) {
    var value=Require(12/q.divisor>0,q.value);
    var first=ReplaceAt(Saved,q.i,value);
    var extra=Append(Saved,value);
    var chosen=if(q.mode==1){extra}else{first};
    var hidden=ReplaceAt(first,q.i,Saved[1]);
    return if(q.mode<0){Saved[q.j]}else{
        if(q.mode==2){hidden[q.j]}else{chosen[q.j]}
    };
}`;
}

function compile(name,text) {
    const src = file(name+".gv");
    fs.writeFileSync(src,text);
    fs.writeFileSync(src+".json",JSON.stringify({schema:"give.project.v3",source:path.basename(src)}));
    const bytes = cli("project-plan",src);
    assert.equal(JSON.parse(bytes).schema,"give.scalar.v17");
    return bytes;
}
const activities = doc => doc.body.exports[0].plan.steps.map(s=>s.activity);

// One independent oracle supplies mathematical numbers for checked/JIT
// CSV, raw i64 bits for Wasm, and typed arguments for the JS reader.
function check(name,bytes,leaves,output,typed,argument,invalid=[]) {
    const plan = file(name+".json");
    fs.writeFileSync(plan,bytes);
    for (const proof of [false,true]) {
        const run = GiveScalar.read(bytes,{proof});
        for (const [args,status,result] of typed) {
            const call = ()=>run(argument(...args));
            const context = name+" JS proof="+proof+" "+args;
            if (status) assert.throws(call,{code:BigInt(status)},context);
            else assert.equal(call(),output==="char" ? String.fromCodePoint(Number(result)) : result,context);
        }
    }
    // Invalid raw input cells have no corresponding typed JS argument.
    const rows = invalid.length ? [...typed,...invalid.map(args=>[args,5]),typed[0]] : typed;
    const input = rows.map(([args])=>args.join(",")+"\n").join("");
    const expected = rows.map(([,status,result=0n])=>status+","+result+"\n").join("");
    const batch = (...args)=>execFileSync("dotnet",args,{input,encoding:"utf8"});
    assert.equal(batch(host,plan),expected,name+" checked");

    const kernel = file(name+"-kernel");
    cli("compile-plan","--target","cil,wasm",plan,kernel);
    const read = f => fs.readFileSync(path.join(kernel,f));
    const api = JSON.parse(read("api.json")), wasm = read("GiveNumeric.wasm");
    const v1 = activities(JSON.parse(bytes)).some(a=>/^ColumnAppend\.(int|long)$/.test(a.name));
    assert.equal(api.schema,v1 ? "give.numeric.v1" : "give.numeric.v2");
    assert.deepEqual(api.leaves,leaves);
    assert.equal(api.output,output);
    assert.equal(api.planSha256,hash(bytes));
    assert.equal(api.assemblySha256,hash(read("GiveNumeric.dll")));
    assert.equal(api.wasmSha256,hash(wasm));
    if (pins[name]) assert.deepEqual([api.assemblySha256,api.wasmSha256],pins[name],name+" pins");
    const mod = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(mod),[]);
    assert.deepEqual(WebAssembly.Module.exports(mod),[{name:"run",kind:"function"}]);
    const {run} = new WebAssembly.Instance(mod).exports;
    for (const [args,status,result=0n] of rows)
        assert.deepEqual(run(...args.map(BigInt)),[status,BigInt.asIntN(64,result)],name+" Wasm "+args);

    const flags = [...leaves,output].map(t=>t==="ulong" ? "1" : "0").join("");
    fs.writeFileSync(path.join(kernel,"PublishedCells.g.cs"),
        `internal static class PublishedCells { internal const string Unsigned = "${flags}"; }\n`);
    const app = file(name+"-app");
    execFileSync("dotnet",["build","Experiments/NumericHost","-c","Release","-m:2","-nr:false","-v:q",
        "-p:NuGetAudit=false","-p:KernelDir="+kernel,"--artifacts-path",file(name+"-obj"),"-o",app]);
    assert.equal(hash(fs.readFileSync(path.join(app,"GiveNumeric.dll"))),api.assemblySha256);
    assert.equal(batch(path.join(app,"GiveApp.dll")),expected,name+" JIT");
    console.log("PASS",name,rows.length,"ABI rows,",typed.length,"typed rows per JS mode");
}

// Check the complete inline literal including its type digest and byte order.
function window(port,width,values) {
    const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
    const shape = digest("owned-tree-le.v1","scalar",port);
    const type = digest("collection-le.v1","Array",shape,"");
    const bytes = Buffer.alloc(44+values.length*width);
    bytes.write("GIVECOL1");
    bytes.write(type,8,"hex");
    bytes.writeUInt32LE(values.length,40);
    values.forEach((v,i)=>{
        for (let j=0;j<width;j++) bytes[44+i*width+j] = Number((v>>BigInt(8*j))&255n);
    });
    return bytes;
}

function query(port) {
    return (mode,i,j,divisor,value)=>({type:"Query",fields:{
        mode:BigInt(mode),i:BigInt(i),j:BigInt(j),divisor:BigInt(divisor),
        value:port==="char" ? String.fromCodePoint(Number(value)) : value
    }});
}

function matrix(t) {
    const [port,width,left,right] = t;
    const bytes = compile(port,source(t));
    const ops = activities(JSON.parse(bytes));
    for (const op of ["ColumnSet","ColumnAppend","ColumnGet"])
        assert(ops.some(a=>a.name===op+"."+port),port+" missing "+op);
    const saved = [left,right].map(s=>port==="char" ? BigInt(s.codePointAt(1)) : BigInt(s.replace(/[UL]+$/,"")));
    const literal = window(port,width,saved);
    const tables = ops.filter(a=>a.name==="Bytes");
    assert(tables.length);
    for (const table of tables) assert.deepEqual(Buffer.from(table.bytes,"base64"),literal,port);

    const rows = [];
    function add(mode,i,j,d,value) {
        const args = [mode,i,j,d,value];
        const copy = saved.slice();
        if (mode>=0) {
            if (d===0) return rows.push([args,2]);
            if (d<0 || d>12) return rows.push([args,4]);
            if (mode===1) copy.push(value);
            else {
                if (i<0 || i>=copy.length) return rows.push([args,3]);
                copy[i]=value;
                if (mode===2) copy[i]=saved[1];
            }
        }
        rows.push(copy[j]===undefined ? [args,3] : [args,0,copy[j]]);
    }
    // Include the old 2^32 miss marker on *both* arms. It is a legal
    // value in either 64-bit column, as are all-ones and the top bit.
    const values = [...saved,0n,1n,...(width===8 ? [1n<<32n] : []),
        ...(port==="char" ? [0x10ffffn] : [])];
    for (const value of values) {
        for (const j of [0,1,2]) {
            add(0,0,j,1,value);
            add(1,min,j,1,value);
            add(2,0,j,1,value);
        }
        add(0,1,1,1,value);
        add(-1,max,0,0,value);
    }
    // Even an overwritten value must fault before either bounds check.
    for (const i of [min,-1,0,2,max]) {
        for (const d of [0,-1,13,1]) add(2,i,0,d,1n);
        add(1,0,i,1,1n);
    }
    const abiOnly = [[max+1,0,0,0,0n]];
    if (width<8) {
        const invalid = port==="char" ? [0xd800n,0x110000n] :
            port.startsWith("u") || port==="byte" ? [-1n,saved[0]+1n] : [saved[0]-1n,saved[1]+1n];
        for (const value of invalid) abiOnly.push([-1,0,0,0,value]);
    }
    check(port,bytes,["int","int","int","int",port],port,rows,query(port),abiOnly);
}

// A runtime choice leaves room for one last append on just one path.
// Eight-byte cells leave four unused bytes below the inclusive 1 MiB cap.
function capacity([port,width,left]) {
    const name = "Cap_"+port;
    const doc = JSON.parse(compile(name,`namespace Test;
private const ${port}[] Saved=Append(${port}[](),${left});
public int main(int n) {
    var a=Append(Saved,${left});
    var b=if(n==0){a}else{Append(a,${left})};
    return if(n<0){Count(Append(Append(a,${left}),${left}))}else{Count(Append(b,${left}))};
}`));
    const tables = activities(doc).filter(a=>a.name==="Bytes");
    assert.equal(tables.length,1);
    const limit = Math.floor(((1<<20)-44)/width);
    const data = Buffer.alloc(44+width*(limit-2));
    Buffer.from(tables[0].bytes,"base64").copy(data);
    data.writeUInt32LE(limit-2,40);
    tables[0].bytes=data.toString("base64");
    check(name,Buffer.from(JSON.stringify(doc)),["int"],"int",
        [[[0],0,BigInt(limit)],[[1],5],[[-1],5],[[0],0,BigInt(limit)]],BigInt);
}

// Both calls specialize the same step. The captured edits must match
// only their own row, including after a previous iteration missed.
function capture([port,,left,right]) {
    const name = "Capture_"+port;
    const bytes = compile(name,`namespace Test;
private const ${port}[] Saved=Append(Append(${port}[](),${left}),${right});
private record Query { int mode; int i; int j; int divisor; ${port} value; }
private int Find(${port}[] cells, ${port} key) {
    var found=-1;
    for(var i=0; i<Count(cells); i++){
        if(cells[i]==key){found=i;break;}
    }
    return found;
}
public int main(Query q) {
    var chosen=if(q.mode==1){Append(Saved,q.value)}else{ReplaceAt(Saved,q.i,q.value)};
    return 10*Find(chosen,q.value)+Find(Saved,q.value);
}`);
    const calls = activities(JSON.parse(bytes)).filter(a=>a.name.startsWith("Iterate."));
    assert.equal(calls.length,2);
    assert.equal(calls[0].name,calls[1].name);
    const base = [left,right].map(s=>BigInt(s.replace(/[UL]+$/,"")));
    const rows = [];
    for (const value of [...base,1n<<32n,0n,1n]) {
        for (const [mode,i] of [[0,0],[0,1],[1,-1],[0,2]]) {
            const args = [mode,i,0,1,value];
            if (mode===0 && i===2) rows.push([args,3]);
            else {
                const changed = base.slice();
                changed[mode===1 ? 2 : i] = value;
                rows.push([args,0,BigInt(10*changed.indexOf(value)+base.indexOf(value))]);
            }
        }
    }
    check(name,bytes,["int","int","int","int",port],"int",rows,query(port));
}

for (const t of ports) matrix(t);
for (const t of ports.filter(([port])=>["byte","short","uint","ulong"].includes(port))) capacity(t);
for (const t of ports.filter(t=>t[1]===8)) capture(t);
