// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/collections-check.cjs [directory-of-dotnet-frames]
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
const {readFileSync} = require("node:fs");
const {join} = require("node:path");
const {frame} = require("./frozen-check.cjs");
require("./collections.js");
const {load} = GiveCollections;
const MiB = 1 << 20;

// Test producer. Build expected bytes and approvals independently of the reader.
const hash = (...parts) => createHash("sha256").update(parts.join("\0")).digest();
const shape = t => hash("give.frozen.type.v1","owned-tree-le.v1",
    t.producer ? "package."+t.producer : "scalar",t.port).toString("hex");
const type = s => hash("give.frozen.type.v1","collection-le.v1",s.kind,shape(s.item),s.value ? shape(s.value) : "");
const array = item => ({kind:"Array",item});
const set = item => ({kind:"Set",item});
const map = (item,value) => ({kind:"Map",item,value});
const int = {port:"int"}, text = {port:"text"}, bool = {port:"bool"};
const cat = (...parts) => Buffer.concat(parts);
const u8 = (...bytes) => Buffer.from(bytes);
function word(i) {
    const b = Buffer.alloc(4);
    b.writeInt32LE(i);
    return b;
}
function leaf(x) {
    const b = Buffer.from(x);
    return cat(word(b.length),b);
}
const lines = (...strings) => leaf(cat(...strings.map(leaf)));
const header = (s,n) => cat(Buffer.from("GIVECOL1"),type(s),word(n));
const rows = (s,...entries) => cat(header(s,entries.length),...entries);
function fixture(schemas,blobs,order=schemas.map((_,i)=>i)) {
    return {...frame(blobs,order.map((b,i)=>[b,0,blobs[b].length,type(schemas[i])])),schemas};
}
function single(s,...entries) { return fixture([s],[rows(s,...entries)]); }
function open(f,policy) { return load(f.wire,f.pin,f.refs,f.schemas,policy); }
const limit = resource => e => e instanceof GiveFrozen.LimitError && e.resource === resource &&
    e.required > e.limit;
function dotnet(name,f) {
    // Only the wire comes from disk. Trust neither a sidecar nor the wire for approval.
    if (process.argv[2]) {
        const wire = readFileSync(join(process.argv[2],name+".gtb"));
        assert(wire.equals(f.wire),name+" .NET frame differs from independent encoding");
        f.wire = wire;
    }
    return f;
}

async function numbers() {
    const schema = array(int), count = 600000;
    const b = Buffer.alloc(44+4*count);
    header(schema,count).copy(b);
    for (let i=0;i<count;i++) b.writeInt32LE(i-123,44+i*4);
    const f = dotnet("numbers",fixture([schema],[b]));
    assert.equal(f.pin,"434b394afd142286adbd84f1aab844fac43d52b52c88f6b764f5180b22b918f1");
    assert.deepEqual(f.refs,[{
        id:"3b876a27f84dfa72725a40141f303acdf2d26fcfd0567a16660ee226d46d86b8",
        typeId:"473f8a4be87595acac3717815602dd82b2a16c33ee46ff814a2700725ed15252"
    }]);
    const [a] = await open(f,{count,bytes:b.length,totalCount:count,totalBytes:b.length});
    assert.equal(a.count,count);
    assert.equal(a.typeId,f.refs[0].typeId);
    for (let i=0;i<count;i++) assert.equal(a.at(i),BigInt(i-123));
    for (const i of [-1,count,1.5,0n,NaN]) assert.throws(()=>a.at(i),{code:3n});
    for (const method of ["keyAt","tryGet","contains"]) assert.throws(()=>a[method](0),TypeError);
}

async function seeds() {
    const a = array(int), m = map({port:"char"},{port:"uint"}), s = set(text);
    const blobs = [rows(a,...[1,4,9,16].map(word)),
        rows(m,cat(word(65),word(-2)),cat(word(128640),word(-1))),rows(s,leaf("Å"),leaf("sale"))];
    const f = dotnet("seeds",fixture([a,m,s,a],blobs,[0,1,2,0]));
    const totalBytes = blobs.reduce((n,b)=>n+b.length,0);
    const limits = {count:4,bytes:Math.max(...blobs.map(b=>b.length)),totalCount:8,totalBytes};
    for (const [k,n] of Object.entries(limits)) await assert.rejects(open(f,{[k]:n-1}),limit(k));
    await assert.rejects(open(f,{table:{referencedBytes:totalBytes}}),limit("referencedBytes"));
    await assert.rejects(open({...f,pin:"0".repeat(64)}),/Unapproved/);
    await assert.rejects(open({...f,refs:f.refs.slice().reverse()}),/binding/);
    await assert.rejects(open({...f,schemas:[a,m,s,set(int)]}),/schema/);
    await assert.rejects(open({...f,schemas:[a,m,s]}));
    await assert.rejects(open({...f,refs:undefined}));
    await assert.rejects(open({...f,schemas:undefined}));
    for (const policy of [{totalCount:-1},{totalBytes:NaN},{count:0.1},{unknown:3}])
        await assert.rejects(open(f,policy),TypeError);
    const pending = open(f,limits);
    f.schemas[0] = set(int);
    f.refs[1].id = "";
    limits.totalBytes = 0;
    const slots = await pending;
    f.wire.fill(0);
    assert(Object.isFrozen(slots) && slots.every(Object.isFrozen));
    assert.equal(slots[0],slots[3]);
    assert.equal(slots[3].at(3),16n);
    assert.equal(slots[1].tryGet("🚀"),4294967295n);
    assert.equal(slots[1].tryGet("A"),4294967294n);
    assert.equal(slots[1].keyAt(1),"🚀");
    assert.equal(slots[1].tryGet("a"),null);
    assert.throws(()=>slots[1].contains("ab"));
    assert(slots[2].contains("Å"));
    assert.equal(slots[2].tryGet("sale"),"sale");
    assert(!slots[2].contains("A\u030A"));
}

async function prices() {
    const producer = "d8e2b417cca25fec902a8b839c45fa1f6d073706e52d4127da83bd5c84eeae69";
    const price = {port:"record.Price.amount.(Money.cents.int.currency.text).code.bytes.tags.lines@unit.Pricing",producer};
    const money = {port:"record.Money.cents.int.currency.text@unit.Pricing",producer};
    const byName = map(text,price), byMoney = map(money,int);
    const amount = cat(word(-1),leaf("USD")), tags = ["","sale","\uFEFFx\r\n\0","🦋"];
    const row = cat(amount,leaf([0,255]),lines(...tags));
    const p = rows(byName,cat(leaf("a"),row),cat(leaf("é"),row));
    const q = rows(byMoney,cat(amount,word(7)));
    const f = dotnet("prices",fixture([byName,byMoney,byName],[p,q],[0,1,0]));
    assert.equal(f.pin,"d2b16ed263f74c98a6fd1f36cd067fb497ab37e2738e7a29bdedceaff7eddfdf");
    const [prices,index,alias] = await open(f);
    const key = {...money,fields:{cents:-1n,currency:"USD"}};
    const expected = {...price,fields:{amount:key,code:Uint8Array.of(0,255),tags}};
    assert.equal(alias,prices);
    assert.equal(index.tryGet(key),7n);
    assert.deepEqual(index.keyAt(0),key);
    assert.throws(()=>index.contains({...key,producer:"0".repeat(64)}));
    assert.throws(()=>index.contains({...key,fields:{...key.fields,extra:true}}));
    const echo = prices.tryGet("é");
    assert.deepEqual(echo,expected); // Structural data, despite a negative price.
    echo.fields.amount.fields.cents = 1n;
    echo.fields.code.fill(9);
    echo.fields.tags.pop();
    echo.fields = null;
    assert.deepEqual(alias.at(1),expected);
    assert.deepEqual(alias.at(0),expected);
    for (const wrong of [{...price,producer:"1".repeat(64)},
        {...price,port:price.port.replace("Pricing","Other")},{...price,port:price.port.replace("tags","labels")}])
        await assert.rejects(open({...f,schemas:[map(text,wrong),byMoney,byName]}),/schema|layout/);
    const conflict = {...money,port:money.port.replace("cents.int","cents.uint")};
    await assert.rejects(open({...f,schemas:[byName,map(conflict,int),byName]}),/Conflicting/);
    p[p.length-1] = 0xff; // Last line of a dormant nested value, under fresh pins.
    await assert.rejects(open(fixture([byMoney,byName],[q,p])),TypeError);
}

async function scalars() {
    const domains = [
        ["int",word(-2147483648),-2147483648n,2147483648n],
        ["long",cat(word(0),word(-2147483648)),-(1n<<63n),1n<<63n],
        ["uint",word(-1),4294967295n,-1n],["ulong",Buffer.alloc(8,255),(1n<<64n)-1n,1n<<64n],
        ["short",u8(0,128),-32768n,-32769n],["ushort",u8(255,255),65535n,65536n],
        ["byte",u8(255),255n,255],["sbyte",u8(128),-128n,128n],
        ["bit",u8(1),1n,2n],["char",word(0x10ffff),"\u{10ffff}","\uD800"],
        ["bool",u8(1),true,1n],["text",leaf("A\0🎁"),"A\0🎁","\uDC00"],
        ["bytes",leaf([0,255]),Uint8Array.of(0,255),new Int8Array(2)],
        ["lines",lines("","é","a\nb"),["","é","a\nb"],["a",null]]
    ];
    const schemas = domains.map(([port])=>set({port}));
    const slots = await open(dotnet("all",fixture(schemas,domains.map(([,b],i)=>rows(schemas[i],b)))));
    for (const [i,[,,value,bad]] of domains.entries()) {
        const slot = slots[i];
        assert.deepEqual(slot.keyAt(0),value);
        assert.deepEqual(slot.tryGet(value),value);
        assert(slot.contains(value));
        assert.throws(()=>slot.tryGet(bad));
        const copy = slot.at(0);
        if (typeof copy === "object") copy.fill(42);
        assert.deepEqual(slot.at(0),value);
    }
}

async function ordering() {
    const [a] = await open(single(array(int),word(2),word(1),word(2)));
    assert.deepEqual([0,1,2].map(a.at),[2n,1n,2n]);
    // Deliberately different from mathematical and Unicode code point order.
    const keys = [0,256,1,-1];
    const [m] = await open(single(map(int,bool),...keys.map((n,i)=>cat(word(n),u8(i%2)))));
    assert.deepEqual(keys.map((_,i)=>m.keyAt(i)),keys.map(BigInt));
    assert.equal(m.tryGet(0n),false);
    assert.equal(m.tryGet(256n),true);
    assert.equal(m.tryGet(42n),null);
    const strings = ["","Z","ab","é","e\u0301","\uFEFF","🚀","a".repeat(256)]
        .sort((a,b)=>Buffer.compare(leaf(a),leaf(b)));
    const [s] = await open(single(set(text),...strings.map(leaf)));
    assert.equal(s.keyAt(1),"a".repeat(256));
    for (const [i,k] of strings.entries()) {
        assert.equal(s.keyAt(i),k);
        assert.equal(s.tryGet(k),k);
    }
    assert(!s.contains("é".repeat(MiB)));
    assert.throws(()=>s.contains("x".repeat(MiB+1)));
    const [empty] = await open(single(set({port:"lines"})),{count:0,bytes:44,totalCount:0,totalBytes:44});
    assert(!empty.contains(["x".repeat(MiB)]));
    assert.throws(()=>empty.contains(["é".repeat(MiB-1),"\uD800"]));
    assert.throws(()=>empty.contains("bad"));
    assert.throws(()=>empty.keyAt(0),{code:3n});
    const [max] = await open(single(set({port:"lines"}),leaf(Buffer.alloc(4*65536))));
    assert.equal(max.keyAt(0).length,65536);
    assert(max.contains(Array(65536).fill("")));
}

async function preflight() {
    assert.deepEqual(GiveCollections.defaults,{count:MiB,bytes:16*MiB,totalCount:2*MiB,totalBytes:32*MiB});
    assert.deepEqual(await open(fixture([],[])),[]);
    const a = array(bool), b = array(int);
    const dormant = rows(a,u8(2)), ok = rows(b,word(1));
    const f = fixture([a,b],[dormant,ok]);
    await assert.rejects(open(f),/Noncanonical/);
    await assert.rejects(open(f,{totalCount:1}),limit("totalCount"));
    await assert.rejects(open(f,{totalBytes:92}),limit("totalBytes"));
    await assert.rejects(open({...f,schemas:[a,set(int)]}),/schema/);
    const badHeader = Buffer.from(ok);
    badHeader[0] = 0;
    await assert.rejects(open(fixture([a,b],[dormant,badHeader])),/header/);
    await assert.rejects(open(fixture([a,b],[dormant,rows(b,u8(1))])),/count/);
    const c = array({port:"bytes"});
    const outer = rows(c,leaf(ok));
    const overlap = frame([outer],[[0,48,ok.length,type(b)],[0,0,outer.length,type(c)]]);
    await assert.rejects(open({...overlap,schemas:[b,c]}),/Overlapping/);
    const adjacent = frame([cat(u8(9),ok,ok)],[[0,49,48,type(b)],[0,1,48,type(b)],[0,49,48,type(b)]]);
    const two = {...adjacent,schemas:[b,b,b]};
    await assert.rejects(open(two,{totalBytes:95}),limit("totalBytes"));
    const [x,y,z] = await open(two,{totalCount:2,totalBytes:96});
    assert.equal(x,z);
    assert.notEqual(x,y);
    assert.equal(y.at(0),1n);
    const big = array({port:"byte"});
    // Each distinct window meets its own limit. The third exceeds the default total.
    const large = [0,1,2].map(n=>cat(header(big,MiB),Buffer.alloc(MiB,n)));
    await assert.rejects(open(fixture([big,big,big],large)),limit("totalCount"));
}

async function malformed() {
    const a = array(int);
    const reject = (s,...items) => assert.rejects(open(single(s,...items)));
    // Every negative body case has a valid directory pin, type and payload digest.
    for (const b of [Buffer.alloc(43),header(a,-1),header(a,1),header(a,MiB+1),
        rows(set(int),word(0)),cat(header(a,0),u8(0)),rows(a,u8(1,2,3))])
        await assert.rejects(open(fixture([a],[b])));
    await reject(set(int),word(1),word(256));
    await reject(set(int),word(1),word(1));
    await reject(map(int,bool),cat(word(0),u8(0)),cat(word(0),u8(1)));
    await reject(set(text),leaf("aa"),leaf("z"));
    await reject(array({port:"bit"}),u8(2));
    for (const n of [-1,0xd800,0xdfff,0x110000]) await reject(set({port:"char"}),word(n));
    for (const b of [leaf([0xc0,0x80]),leaf([0xed,0xa0,0x80]),word(-1),word(12),leaf(Buffer.alloc(MiB+1))])
        await reject(array(text),b);
    for (const b of [leaf(word(-1)),leaf(word(1)),leaf([0]),leaf(leaf([255])),leaf(Buffer.alloc(4*65537))])
        await reject(array({port:"lines"}),b);
    const producer = "2".repeat(64);
    const four = array({port:"record.W.a.bytes.b.bytes.c.bytes.d.bytes@unit.W",producer});
    const block = leaf(Buffer.alloc(MiB));
    await reject(four,cat(block,block,block,block));
    const [exact] = await open(single(four,cat(block,block,block,leaf(Buffer.alloc(MiB-16)))));
    assert.equal(exact.at(0).fields.d.length,MiB-16);
    for (const port of ["record.A@unit.P","record.A.x.int.x.int@unit.P","record.A.x.int@unit.1",
        "record.A.x.view@unit.P","record.A.x.(B.y.int@unit.P","record.A.x.int@other.P",
        "record."+Array.from({length:32},(_,i)=>"A"+i+".x.(").join("")+"B.y.int"+")".repeat(32)+"@unit.P"])
        await reject(array({port,producer}));
    const keys = Array.from({length:257},(_,i)=>"x"+i);
    const widePort = "record.A"+keys.map(k=>"."+k+".int").join("")+"@unit.P";
    const wide = array({port:widePort,producer});
    const row = cat(...keys.map((_,i)=>word(i)));
    const [decoded] = await open(single(wide,row));
    assert.deepEqual(decoded.at(0).fields,Object.fromEntries(keys.map((k,i)=>[k,BigInt(i)])));
    await reject(wide,row.subarray(0,row.length-1));
    await reject(array({port:widePort.replace(".x256.int",".x0.int"),producer}));
    await reject(array({port:"int",producer}));
    const special = array({port:"record.X.__proto__.int.constructor.bool@unit.P",producer});
    const [record] = await open(single(special,cat(word(5),u8(1))));
    assert.deepEqual(record.at(0).fields,{["__proto__"]:5n,constructor:true});
    await assert.rejects(open({...single(a),schemas:[{...a,typeId:type(a).toString("hex")}]}));
}

async function main() {
    await numbers();
    await seeds();
    await prices();
    await scalars();
    await ordering();
    await preflight();
    await malformed();
    console.log("PASS GIVECOL1, all 600000 cells, 14 scalar domains, nested records, aliases, ordering, budgets and malformed windows");
    if (process.argv[2]) console.log("PASS exact .NET numbers, seeds, prices and all frames");
}
main().catch(e=>{ console.error(e); process.exitCode=1; });
