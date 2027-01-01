// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/frozen-reader-check.cjs [Lookup-directory]
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
const {frame} = require("./frozen-check.cjs");
require("./scalar.js");

const arg = (type = "bytes", literal = 0) => ({form:"argument", name:"Parameter", type, literal});
const c = literal => ({form:"constant", name:"Const", type:"int", literal});
const op = (name, type, ...inputs) => ({form:name === "Select" ? "select" : "apply", name, type, inputs});
function graph(items) {
    const steps = items.map((a, i) => ({
        activity:{id:i+1, form:a.form, name:a.name, type:a.type, inputs:[], guards:[], after:[],
            effect:"pure", resource:null, literal:null, ...a},
        previous:null
    }));
    return {steps, result:steps.length, roots:[steps.length]};
}
function plan(items, version = 1, extra = []) {
    return Buffer.from(JSON.stringify({schema:"give.scalar.v" + version,
        body:{schema:"monad.computation.v" + (version === 9 ? 3 : 1),
            exports:[{name:"main", plan:graph(items)}, ...extra]}}));
}

// Independent test producer. The production binding accepts only an external pin.
function approve(bytes, table) {
    const hash = createHash("sha256");
    function length(n) { const b = Buffer.alloc(4); b.writeUInt32LE(n); hash.update(b); }
    function field(b) { length(b.length); hash.update(b); }
    field(Buffer.from("give.frozen.reader.v1"));
    field(bytes);
    field(Buffer.from(table.pin, "hex"));
    length(table.bindingCount);
    for (let i = 0; i < table.bindingCount; i++) {
        const {id, typeId} = table.referenceAt(i);
        field(Buffer.from(id, "hex"));
        field(Buffer.from(typeId, "hex"));
    }
    return hash.digest("hex");
}

async function load(slots, data = [11,22,33,44]) {
    const {wire,pin,refs} = frame([Buffer.from(data)], slots);
    const table = await GiveFrozen.load(wire,pin,refs);
    wire.fill(0);
    return table;
}

async function lookupDirectory(directory) {
    const file = name => require("node:fs").readFileSync(require("node:path").join(directory,name));
    const pin = "79cdb6a2463cab83fea57fa66b3c9a943abe9a39bd584eafe0ec161f88567c07";
    for (const proof of [false,true]) {
        const source = {frame:file("table.gtb"),tablePin:file("table.sha256").toString()};
        const run = await GiveFrozen.bind(file("reader.json"),source,pin,{proof});
        source.frame.fill(0);
        assert.deepEqual(run.inputs,["int"]);
        for (let page = 0; page < 64; page++)
            for (const offset of [0,65535])
                assert.equal(run([BigInt(page*65536+offset)]),BigInt(page));
        for (const index of [-2147483648n,-1n,4194304n,2147483647n])
            assert.throws(() => run([index]),{code:3n});
    }
    console.log("PASS Lookup deployment, 64 pages, both boundaries and signed extremes");
}

async function main() {
    const one = await load([[0,1,2]]);
    const pair = await load([[0,0,2],[0,2,2]]);
    const reverse = await load([[0,2,2],[0,0,2]]);
    const alias = await load([[0,0,2],[0,0,2]]);
    const {bind} = GiveFrozen;
    const read = (bytes, table = one, proof = true) => bind(bytes, table, approve(bytes,table), {proof});

    // Canonical .NET ScalarPlan.Write() vectors. The second contains escaped
    // HTML and non-ASCII text in a dormant branch. Re-encoding changes its pin.
    const first = plan([arg(),c(0),c(0),c(1),op("Slice","view",1,2,4),op("ByteAt","int",5,3)]);
    const pin = "4dbcb736e12749efb004fa5bfcf6fa7c720112bbba4f4f114d448e220019a631";
    assert.equal(approve(first,one),pin);
    const encoded = frame([Buffer.from([11,22,33,44])],[[0,1,2]]);
    const source = {frame:encoded.wire,tablePin:encoded.pin};
    const deployed = await bind(first,source,pin);
    assert.equal(deployed(),22n);
    await assert.rejects(GiveFrozen.load(encoded.wire,encoded.pin,null,{}, {plan:first,pin}), /binding count/);
    await assert.rejects(bind(first,source,pin,{limits:{storedBytes:3}}), GiveFrozen.LimitError);
    await assert.rejects(bind(first,{...source,tablePin:pin},pin), /Unapproved/);
    const corrupt = {...source,frame:Buffer.from(encoded.wire)};
    corrupt.frame[corrupt.frame.length-1] ^= 1;
    await assert.rejects(bind(first,corrupt,one.pin), /Unapproved frozen reader/);
    await assert.rejects(bind(first,corrupt,pin), /payload digest/);
    const stale = frame([Buffer.from([11,22,33,45])],[[0,1,2]]);
    await assert.rejects(bind(first,{frame:stale.wire,tablePin:stale.pin},pin), /Unapproved frozen reader/);
    encoded.wire.fill(0);
    assert.equal(deployed(),22n);
    const input = Buffer.concat([Buffer.from([7]),first]).subarray(1);
    const pending = bind(input,one,pin);
    input.fill(0);
    const lookup = await pending;
    assert.equal(lookup(),22n);
    assert.throws(() => lookup([0n]), TypeError);
    const plain = plan([arg(),c(0),op("Truth","bool",2),op("Flag","int",3),
        {form:"constant",name:"Text",type:"text",text:"a&<é",guards:[4]},
        {...op("Length","int",5),guards:[4]}, {...c(0),guards:[-4]},
        {...op("ByteAt","int",1,7),guards:[-4]}, op("Select","int",4,6,8)],9);
    const escaped = Buffer.from(plain.toString().replace("a&<é","a\\u0026\\u003C\\u00E9"));
    const escapedPin = "211d9b89c16cf65914328094ec6eea7dcf38f7dc61d4000980c36793ff4d234c";
    assert.equal((await bind(escaped,one,escapedPin))(),22n);
    await assert.rejects(bind(plain,one,escapedPin), /Unapproved/);
    for (const wrong of [one.pin,pin.toUpperCase(),null,pin + "\n"])
        await assert.rejects(bind(first,one,wrong), /Unapproved|SHA-256/);
    await assert.rejects(bind(Buffer.concat([first,Buffer.from("\n")]),one,pin), /Unapproved/);
    await assert.rejects(bind(first,await load([[0,1,2]],[11,22,33,45]),pin), /Unapproved/);
    await assert.rejects(bind(first,{...one},pin), /verified/);
    await assert.rejects(bind(first,new Proxy(one,{}),pin), /verified/);
    await assert.rejects(bind(Buffer.alloc((16<<20)+1),one,pin), /16 MiB/);
    await assert.rejects(read(first,pair), /input count/);
    await assert.rejects(read(first,await load([[0,1,2,Buffer.alloc(32)]])), /raw bytes/);
    const view = one.resolve(0,one.referenceAt(0));
    const scalar = GiveScalar.read(first, {table:one}, one);
    assert.equal(scalar(Uint8Array.of(33)),33n);
    assert.throws(() => scalar(view),TypeError);
    assert.throws(() => scalar({...view, [Symbol.toStringTag]:"Uint8Array"}),TypeError);

    const key = "record.Q.a.bytes.index.int.inner.(Key.ok.bool.b.bytes).unused.char";
    const select = plan([arg(key),op("Field.0","bytes",1),op("Field.1","int",1),
        op("Field.2","bool",1),op("Field.3","bytes",1),op("Flag","int",4),
        op("Select","bytes",6,2,5),op("ByteAt","int",7,3)],13);
    await assert.rejects(bind(select,reverse,approve(select,pair)), /Unapproved/);
    const typed = plan([arg("record.Q.s.sbyte.b.byte.a.short.h.ushort." +
        "key.(Key.i.int.data.bytes.ok.bool).u.uint.l.long.v.ulong.flag.bit.c.char"),
        op("Field.4","int",1),op("Field.5","bytes",1),op("ByteAt","int",3,2)],13);
    const valid = [-1n,2n,-3n,4n,1n,true,4294967295n,-(1n<<63n),(1n<<64n)-1n,1n,"😀"];
    const invalid = [-129n,256n,-32769n,65536n,1,0n,1n<<32n,1n<<63n,-1n,2n,"ab"];

    const names = Array.from({length:256}, (_,i) => ".f" + i + ".bytes").join("");
    const wide = plan([arg("record.Many"+names),op("Field.255","bytes",1),op("ByteCount","int",2)],6);
    const wideBytes = Buffer.from(wide.toString().replace("scalar.v6","scalar.wide.v1"));
    const many = Array(255).fill([0,0,1]);
    assert.equal((await read(wideBytes,await load([...many,[0,4,0]])))(),0n);
    await assert.rejects(read(wideBytes,await load(many)), /input count/);
    await assert.rejects(read(wideBytes,await load([...many,[0,0,1],[0,0,1]])), /input count/);
    const controller = new AbortController();
    const cancelled = await bind(first,one,pin,{signal:controller.signal});
    controller.abort();
    assert.throws(cancelled,{name:"AbortError"});

    const q = [arg("record.Q.data.bytes.i.int.j.int"),op("Field.0","bytes",1),
        op("Field.1","int",1),op("Field.2","int",1)];
    const retained = [...q,op("Slice","view",2,3,4),op("Retain","bytes",5)];
    const cap = 1<<20;
    const large = Buffer.alloc(4*cap+1);
    large[cap] = 42;
    const big = await load([[0,0,large.length]],large);
    for (const proof of [false,true]) {
        const run = await read(select,pair,proof);
        assert.deepEqual(run.inputs,["int","bool","char"]);
        assert(Object.isFrozen(run.inputs));
        const ordinary = GiveScalar.read(select,{proof});
        for (const ok of [true,false]) for (const i of [0n,1n]) {
            const input = {type:"Q",fields:{a:Uint8Array.of(11,22), index:i, unused:"😀",
                inner:{type:"Key",fields:{ok,b:Uint8Array.of(33,44)}}}};
            assert.equal(run([i,ok,"😀"]),ordinary(input));
            input.fields.inner.fields.b = view;
            assert.throws(() => ordinary(input),TypeError);
        }
        assert.equal((await read(select,alias,proof))([0n,false,"a"]),11n);
        for (const bad of [null,{},[1n,true],[1n,true,"a",0n],[1n,true,view],[0n,true,"\ud800"]])
            assert.throws(() => run(bad),TypeError);
        assert.throws(() => run([0n,true,"a"],[]), TypeError);
        const all = await read(typed,one,proof);
        assert.equal(all(valid),33n);
        invalid.forEach((bad,i) => assert.throws(() => all(valid.with(i,bad))));
        const direct = await read(plan([...q,op("ByteAt","int",2,3)],6),one,proof);
        const slice = await read(plan([...q,op("Slice","view",2,3,4),op("ByteCount","int",5)],6),one,proof);
        for (const i of [-2147483648n,-1n,2n,2147483647n]) {
            assert.throws(() => direct([i,1n]), {code:5n});
            assert.throws(() => slice([i,1n]), {code:3n});
        }
        assert.equal(slice([2n,0n]),0n);
        const recovery = plan([arg(),c(0),op("Require","bytes",2,1),op("Copy","bytes",1),
            op("Recover","bytes",3,4),op("OptionalValue","bytes",2,5),op("ValueOrDefault","bytes",3),
            op("ByteCount","int",5),op("ByteCount","int",6),op("ByteCount","int",7),
            op("FailureCode","int",3),op("Add","int",8,9),op("Add","int",10,11),op("Add","int",12,13)],4);
        assert.equal((await read(recovery,one,proof))(),6n);
        const mixed = plan([arg(),c(0),op("Byte","bytes",2),op("Select","bytes",2,1,3),
            op("ByteCount","int",4)]);
        assert.equal((await read(mixed,one,proof))(),1n);
        const retain = await read(plan(retained,6),big,proof);
        const copy = retain([1n,BigInt(cap)]);
        assert.equal(copy.length,cap);
        assert.equal(copy[cap-1],42);
        copy.fill(0);
        assert.deepEqual(retain([BigInt(cap),1n]),Uint8Array.of(42));
        assert.throws(() => retain([0n,BigInt(cap+1)]),{code:5n});
        const attempt = await read(plan([...retained,op("FailureCode","int",6),
            op("ValueOrDefault","bytes",6),op("PublishResult","result.bytes",7,8)],6),big,proof);
        assert.deepEqual(attempt([0n,BigInt(cap+1)]),{ok:false,error:5,value:null});
        assert.deepEqual(attempt([BigInt(cap),1n]),{ok:true,error:0,value:Uint8Array.of(42)});
        // Assuming the ordinary 1 MiB argument bound would incorrectly prove this Add safe.
        const add = plan([arg(),op("ByteCount","int",1),c(2147483647-cap),op("Add","int",2,3)]);
        assert.throws(() => GiveScalar.read(add,{proof})(large), /byte limit/);
        assert.throws(await read(add,big,proof),{code:1n});
    }

    // These are valid scalar programs. Re-approve each to exercise admission,
    // including paths with no demand and paths that could publish a raw view.
    const programs = [
        plan([arg()]), plan([arg("int"),c(0)]),
        ...["text","lines"].map(t=>plan([arg("record.Q.x.bytes.hidden."+t),c(1)],6)),
        plan([arg("record.Q.x.bytes.hidden.bytes"),c(1)],6),
        plan([arg(),c(0),op("Require","bytes",2,1)]),
        plan([arg(),c(0),op("Byte","bytes",2),op("Select","bytes",2,1,3)]),
        plan([arg(),op("Copy","bytes",1),op("ValueOrDefault","bytes",2)],3),
        plan([arg(),c(0),op("PublishResult","result.bytes",2,1)],4),
        plan([arg(),c(0),op("ReplaceByte","bytes",1,2,2),c(7)],3),
        plan([arg(),op("ConcatBytes","bytes",1,1),c(7)]),
        plan([arg(),c(0),{...op("Hex","text",1),guards:[2]},c(7)]),
        plan([arg(),op("Pack","state.bytes",1),c(7)],3),
        plan([arg(),c(1),op("Fold.Step","int",2,2)],2,
            [{name:"Step",plan:graph([arg("int"),arg("int",1),op("Add","int",1,2)])}])
    ];
    for (const bytes of programs) {
        GiveScalar.read(bytes);
        await assert.rejects(read(bytes), /frozen/i);
    }
    const malformed = Buffer.from(first.toString().replace('"effect":"pure"','"effect":"write"'));
    await assert.rejects(read(malformed), /Invalid slot/);
    if (process.argv[2]) await lookupDirectory(process.argv[2]);
    console.log("PASS frozen scalar identity, typed leaves, checked and guided runs, ownership and refusals");
}
main().catch(e => { console.error(e); process.exitCode = 1; });
