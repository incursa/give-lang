// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/PipelineJS/typed-source.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const {frame} = require("./frozen-check.cjs"); // independent test encoder and frozen.js
require("./collections.js");

assert(process.argv[2],"Expected a new output directory.");
const root = path.resolve(process.argv[2]);
fs.mkdirSync(root);
const cli = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
const hash = data=>createHash("sha256").update(data).digest("hex");
function invoke(args,input="",reject) {
    const p = spawnSync("dotnet",args,{input,encoding:"utf8"});
    if (p.error) throw p.error;
    assert.equal(p.status,reject ? 1 : 0,args.join(" ")+"\n"+p.stderr+p.stdout);
    if (reject) {
        assert.equal(p.stdout,"");
        assert.match(p.stderr,reject);
    } else assert.equal(p.stderr,"");
    return p.stdout;
}
function freeze(name,src,expected,schemas) {
    const dir = path.join(root,name);
    const pin = invoke([cli,"freeze",src,dir]).trim();
    const read = file=>fs.readFileSync(path.join(dir,file));
    const raw = read("query.json");
    assert.equal(hash(raw),pin);
    const q = JSON.parse(raw);
    assert.equal(q.schema,"give.collections.v1");
    assert.notEqual(q.table,pin);
    assert.equal(q.table,expected.pin);
    assert.equal(read("table.sha256").toString(),expected.pin);
    assert.deepEqual(q.slots,schemas.map((s,i)=>({...s,...expected.refs[i]})));
    const wire = read("table.gtb");
    assert(wire.equals(expected.wire),name+" table differs from independent encoding");
    return {dir,pin,wire};
}
function checked({dir,pin},cases) {
    const input = cases.map(([args])=>JSON.stringify(args.map(String))+"\n").join("");
    const raw = invoke([cli,"frozen",dir,pin,"--checked"],input);
    assert.deepEqual(raw.trim().split("\n").map(JSON.parse),cases.map(([,v])=>
        typeof v==="string" ? {ok:false,error:v} : {ok:true,value:String(v)}));
}

// Derive approvals from the source fixtures. Neither query.json nor the
// incoming table supplies the pin, ordered references or schemas to JS.
const digest = (...parts)=>hash(["give.frozen.type.v1",...parts].join("\0"));
const shape = t=>digest("owned-tree-le.v1",t.producer ? "package."+t.producer : "scalar",t.port);
const type = s=>Buffer.from(digest("collection-le.v1",s.kind,shape(s.item),s.value ? shape(s.value) : ""),"hex");
function int(n) {
    const b = Buffer.alloc(4);
    b.writeInt32LE(n);
    return b;
}
function leaf(data) {
    const b = Buffer.from(data);
    return Buffer.concat([int(b.length),b]);
}
function column(schema,rows) {
    return Buffer.concat([Buffer.from("GIVECOL1"),type(schema),int(rows.length),...rows]);
}
const load = (wire,{pin,refs},schemas)=>GiveCollections.load(wire,pin,refs,schemas);

async function inventory() {
    const schema = {kind:"Array",item:{port:"bytes"}};
    const page = i=>Buffer.alloc(4096,Buffer.from([i%256,1+Math.floor(i/256)]));
    const data = column(schema,Array.from({length:1024},(_,i)=>leaf(page(i))));
    const expected = frame([data],[[0,0,data.length,type(schema)]]);
    const file = freeze("Inventory","examples/tables/Inventory.gv",expected,[schema]);
    const [pages] = await load(file.wire,expected,[schema]);
    file.wire.fill(0);
    assert.equal(pages.count,1024);
    const cases = [[[-1,0],pages.count],[[0,-1],pages.at(0).length]];
    for (const i of [0,1,255,256,511,512,768,1023]) {
        const bytes = pages.at(i);
        assert(bytes instanceof Uint8Array && page(i).equals(bytes));
        for (const bin of [0,1,4094,4095]) cases.push([[i,bin],bytes[bin]]);
        bytes.fill(99);
        assert(page(i).equals(pages.at(i)));
    }
    assert.throws(()=>pages.at(1024),{code:3n});
    checked(file,[...cases,[[1024,0],"Bounds"],[[0,4096],"InvalidValue"]]);
    console.log("Inventory",expected.pin,pages.count,"pages, detached byte samples");
}

const source = `namespace Depot;
private record Item { int price; string name; bytes label; requires Valid; }
private bool Valid(int price, string name, bytes label) { return price > 0; }
private const FrozenSet Codes = FreezeSet(4, Code);
private const FrozenMap Items = FreezeMap(4, Code, Stock);
private const FrozenMap Copy = FreezeMap(4, Code, Stock);
private int Code(int i) { return if (i == 3) {-1} else {if(i==2){256}else{i}}; }
private Item Stock(int i) { return Item(i+1, "café", ConcatBytes(Byte(i), Byte(253))); }
public int main(int k) {
    if (k == -2) { return Count(Codes); }
    if (k == -3) { return Items[42].price; }
    if (k == -1) { return 1 / 0; }
    if (Contains(Codes,k) && Contains(Items,k)) { return Items[k].price + ByteAt(Copy[k].label, 0); }
    return -1;
}
`;

async function depot() {
    const item = {port:"int"};
    // Pin of the checked Stock producer, independent of the query using its records.
    const value = {port:"record.Item.price.int.name.text.label.bytes@unit.Depot",
        producer:"9dba4fbab4198306415dc2242ccada747785ea8af125ece608cd1b288ee1d5b1"};
    const set = {kind:"Set",item}, map = {kind:"Map",item,value};
    const schemas = [set,map,map];
    // Encoded little-endian order, paired with each original producer index.
    const rows = [[0,0],[256,2],[1,1],[-1,3]];
    const keys = column(set,rows.map(([k])=>int(k)));
    const data = column(map,rows.map(([k,i])=>Buffer.concat([int(k),int(i+1),leaf("café"),leaf([i,253])])));
    const encode = bytes=>frame([keys,bytes],[0,1,1].map((b,i)=>[b,0,b ? bytes.length : keys.length,type(schemas[i])]));
    const expected = encode(data);
    function produce(name,text) {
        const file = path.join(root,name+".gv");
        fs.writeFileSync(file,text);
        return freeze(name,file,expected,schemas);
    }
    const first = produce("Fault",source);
    const second = produce("Read",source.replace("return 1 / 0;","return Copy[k].price;"));
    assert.notEqual(first.pin,second.pin);
    invoke([cli,"frozen",second.dir,first.pin,"--checked"],'["-1"]\n',/Unapproved frozen query/);
    const cases = [[[-2],4],[[-3],"Bounds"],[[0],1],[[1],3],[[256],5],[[42],-1]];
    checked(first,[...cases,[[-1],"DivisionByZero"]]);
    checked(second,[...cases,[[-1],4]]);

    // Both queries use exactly the same data. Reading -1 returns the stored
    // record even when the approved checked program would raise a fault.
    const slots = await load(first.wire,expected,schemas);
    first.wire.fill(0);
    assert(Object.isFrozen(slots) && slots.every(Object.isFrozen));
    const [codes,items,alias] = slots;
    assert.equal(alias,items);
    assert.equal(codes.count,4);
    assert.equal(items.count,4);
    assert.equal(items.typeId,expected.refs[1].typeId);
    for (const [p,[k,i]] of rows.entries()) {
        const key = BigInt(k);
        assert.equal(codes.keyAt(p),key);
        assert.equal(items.keyAt(p),key);
        assert(codes.contains(key) && items.contains(key));
        const record = {...value,fields:{price:BigInt(i+1),name:"café",label:Uint8Array.of(i,253)}};
        const echo = items.tryGet(key);
        assert.deepEqual(echo,record);
        echo.fields.label.fill(0);
        echo.fields.price = -1n;
        assert.deepEqual(alias.at(p),record);
    }
    assert(!codes.contains(42n));
    assert.equal(items.tryGet(42n),null);
    assert.throws(()=>items.tryGet("1"),/Invalid integer key/);
    assert.equal(globalThis.GiveScalar,undefined);

    const wire = second.wire;
    await assert.rejects(load(wire,{...expected,pin:first.pin},schemas),/Unapproved/);
    await assert.rejects(load(wire,{...expected,refs:[...expected.refs].reverse()},schemas),/binding/);
    await assert.rejects(load(wire,expected,[set,map,{...map,value:{...value,producer:"0".repeat(64)}}]),/schema/);
    await assert.rejects(load(wire,expected,[{...set,item:{port:"uint"}},map,map]),/schema/);
    const damaged = Buffer.from(wire);
    damaged[damaged.length-1] ^= 1;
    await assert.rejects(load(damaged,expected,schemas),/digest/);
    await assert.rejects(load(wire.subarray(0,-1),expected,schemas),/length/);

    // A newly approved structural value may violate Valid. The data reader
    // checks representation only. It never runs Give constructor predicates.
    const altered = Buffer.from(data);
    altered.writeInt32LE(0,44+4);
    const changed = encode(altered);
    await assert.rejects(load(changed.wire,expected,schemas),/binding/);
    await assert.rejects(load(changed.wire,{...changed,pin:expected.pin},schemas),/Unapproved/);
    const [,structural] = await load(changed.wire,changed,schemas);
    assert.equal(structural.tryGet(0n).fields.price,0n);
    // Damage the last record's UTF-8 and update every enclosing digest.
    const last = altered.lastIndexOf("café");
    assert(last>44);
    altered[last+4] = 0xff;
    const invalid = encode(altered);
    await assert.rejects(load(invalid.wire,invalid,schemas),TypeError);
    console.log("Depot",expected.pin,"three slots, two blobs, distinct checked queries, data only");
}

async function main() {
    invoke(["build","Experiments/Library","-c","Release","-m:2","-nr:false","-v:q","-p:NuGetAudit=false"]);
    await inventory();
    await depot();
    console.log("PASS typed Give sources, checked CLI and independent GiveCollections.load");
}
main().catch(e=>{ console.error(e); process.exitCode=1; });
