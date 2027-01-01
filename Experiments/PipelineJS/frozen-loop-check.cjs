// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/frozen-loop-check.cjs
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
const {frame} = require("./frozen-check.cjs");
require("./scalar.js");

const arg = (type, literal = 0) => ({form:"argument",name:"Parameter",type,literal});
const c = literal => ({form:"constant",name:"Const",type:"int",literal});
const op = (name,type,...inputs) => ({form:name === "Select" ? "select" : "apply",name,type,inputs});
const args = (...types) => types.map(arg);
const call = (...inputs) => op("IterateBytes.Loop0","int",...inputs);
const done = (stop,value) => op("IterationResult","iteration.int",stop,value);
function body(items) {
    const steps = items.map((a,i) => ({activity:{id:i+1,form:a.form,name:a.name,type:a.type,
        inputs:[],guards:[],after:[],effect:"pure",resource:null,literal:null,...a},previous:null}));
    return {steps,result:steps.length,roots:[steps.length]};
}
function plan(main, step, version = 11, extra = []) {
    const entries = [{name:"main",plan:body(main)},{name:"Loop0",plan:body(step)},...extra];
    return Buffer.from(JSON.stringify({schema:"give.scalar.v"+version,
        body:{schema:"monad.computation.v1",exports:entries}}));
}

// Test-only producer. Re-approve invalid uses so a pin mismatch cannot hide them.
function pin(bytes,table) {
    const h = createHash("sha256");
    function size(n) { const b = Buffer.alloc(4); b.writeUInt32LE(n); h.update(b); }
    function field(data) { size(data.length); h.update(data); }
    field(Buffer.from("give.frozen.reader.v1"));
    field(bytes);
    field(Buffer.from(table.pin,"hex"));
    size(table.bindingCount);
    for (let i=0; i<table.bindingCount; i++) {
        const ref = table.referenceAt(i);
        field(Buffer.from(ref.id,"hex"));
        field(Buffer.from(ref.typeId,"hex"));
    }
    return h.digest("hex");
}
async function load(data,...windows) {
    const f = frame([Buffer.from(data)],windows.map(w => [0,...w]));
    const table = await GiveFrozen.load(f.wire,f.pin,f.refs);
    f.wire.fill(0);
    return table;
}
const bind = (p,t,options) => GiveFrozen.bind(p,t,pin(p,t),options);
const sum = [...args("int","int"),c(0),op("Truth","bool",3),op("Add","int",1,2),done(4,5)];
const single = [arg("bytes"),c(0),call(1,2)];
const twice = plan([...single,c(2),op("Slice","view",1,2,4),call(5,3),c(99),op("Recover","int",6,7)],sum);
const query = [arg("record.FrozenInput.t0.bytes.t1.bytes.a0.int"),op("Field.0","bytes",1),
    op("Field.1","bytes",1),op("Field.2","int",1),c(0),call(2,5,4,3)];
// Continue on zero, stop before summing the target, otherwise use the captured window.
const walk = plan(query,[...args("int","int","int","bytes"),c(0),op("Truth","bool",5),
    op("Same","bool",2,3),op("Select","bool",2,7,6),op("Flag","int",8),
    op("ByteAt","int",4,5),op("Add","int",1,2),op("Add","int",11,10),
    op("Select","int",9,1,12),op("Select","int",2,13,1),done(8,14)]);

function trace(count,n) {
    const event = (phase,visits) => ({step:"Loop0",phase,count,visits});
    return [event("open",0),...Array.from({length:n},(_,i)=>event("visit",i+1)),event("close",n)];
}

async function execution(proof,small,pair) {
    const events = [], observeIteration = e => events.push(e);
    const options = maxIterations => ({proof,maxIterations,observeIteration});
    for (const [stop,result,n] of [[2n,0n,2],[255n,5n,3],[-1n,275n,4]]) {
        const run = await bind(walk,pair,options(n));
        assert.throws(()=>run([0]),TypeError);
        assert.deepEqual(events,[]);
        assert.equal(run([stop]),result);
        assert.deepEqual(events.splice(0),trace(4,n));
        const record = {type:"FrozenInput",fields:{t0:Uint8Array.of(0,2,255,9),t1:Uint8Array.of(3),a0:stop}};
        assert.equal(GiveScalar.read(walk,options(n))(record),result);
        assert.deepEqual(events.splice(0),trace(4,n));
    }
    const lazy = await bind(walk,await load([0,2],[0,2],[2,0]),options(2));
    assert.equal(lazy([2n]),0n);
    assert.deepEqual(events.splice(0),trace(2,2));
    assert.throws(()=>lazy([-1n]),{code:5n});
    assert.deepEqual(events.splice(0),trace(2,2));
    const closeFailure = new Error("observer failed during close");
    const bad = await bind(walk,await load([0,2],[0,2],[2,0]),{proof,observeIteration(e) {
        if (e.phase === "close") throw closeFailure;
    }});
    assert.throws(()=>bad([-1n]),e=>e===closeFailure);
    const empty = await bind(plan(single,sum),await load([2,3],[2,0]),options(0));
    assert.equal(empty(),0n);
    assert.deepEqual(events.splice(0),trace(0,0));

    // A scalar BlockResult has no lazy product or nested call. Exercise the
    // work-stack evaluator and a choice with one ordinary byte source.
    const block = [...sum.slice(0,-1),op("BlockResult","iteration.int",4,5)];
    assert.equal((await bind(plan(single,block,12),small,options(2)))(),5n);
    assert.deepEqual(events.splice(0),trace(2,2));
    const mixed = plan([arg("bytes"),c(0),c(8),op("Byte","bytes",3),
        op("Select","bytes",2,1,4),call(5,2)],sum);
    assert.equal((await bind(mixed,small,options(1)))(),8n);
    assert.deepEqual(events.splice(0),trace(1,1));

    const limited = await bind(twice,small,options(3));
    for (let i=0;i<2;i++) {
        assert.throws(limited,/quota/);
        assert.deepEqual(events.splice(0),[...trace(2,2),...trace(2,1)]);
    }
    assert.equal((await bind(twice,small,options(4)))(),10n);
    assert.deepEqual(events.splice(0),[...trace(2,2),...trace(2,2)]);
    // Reuse a real language failure as a host stop. Recover cannot catch it.
    let fault;
    try { lazy([-1n]); } catch (e) { fault=e; }
    assert.equal(fault.code,5n);
    events.length=0;
    for (const cancel of [false,true]) {
        const control = new AbortController();
        const run = await bind(twice,small,{proof,signal:control.signal,observeIteration(e) {
            events.push(e);
            if (e.phase !== "visit") return;
            if (cancel) control.abort(fault);
            else throw fault;
        }});
        assert.throws(run,e=>e===fault);
        assert.deepEqual(events.splice(0),trace(2,1));
    }
}

async function admission(table) {
    async function reject(p,reason) {
        GiveScalar.read(p);
        await assert.rejects(bind(p,table),reason);
    }
    const prefix = [arg("bytes"),c(0),c(2),op("Slice","view",1,2,3),op("Retain","bytes",4)];
    const hex = [...args("int","int","bytes"),c(0),op("Truth","bool",4),
        op("Hex","text",3),op("Length","int",6),op("Add","int",1,7),done(5,8)];
    const length = [...args("int","int","bytes"),c(0),op("Truth","bool",4),
        op("ByteCount","int",3),op("Add","int",1,6),done(5,7)];
    assert.equal((await bind(plan([...prefix,call(1,2,5)],hex),table))(),8n);
    for (const [a,b] of [[1,5],[5,1]]) {
        const two = [...prefix,call(1,2,a),call(5,6,b)];
        assert.equal((await bind(plan(two,length),table))(),8n);
        await reject(plan(two,hex),/Hex/);
        // Both callers are dormant, including the raw alias.
        await reject(plan([...prefix,{...call(1,2,a),guards:[2]},call(5,2,b),c(7)],hex),/Hex/);
    }
    const step = [...args("int","int","bytes"),c(0),op("Truth","bool",4),
        op("Byte","bytes",4),op("Select","bytes",4,6,3),
        {...op("ReplaceByte","bytes",7,4,4),guards:[4]},done(5,1)];
    await reject(plan([...prefix,call(1,2,1)],step),/ReplaceByte/);
    const bytes = [...args("bytes","int","bytes"),c(0),op("Truth","bool",4)];
    for (const [seed,next,reason] of [[1,1,/seed/],[5,3,/IterationResult/]]) {
        const main = [...prefix,op("IterateBytes.Loop0","bytes",1,seed,1)];
        await reject(plan(main,[...bytes,op("IterationResult","iteration.bytes",5,next)]),reason);
    }
    await reject(plan([arg("bytes"),c(0),op("Iterate.Loop0","int",2,2)],sum),/root/);
    await reject(plan([arg("bytes"),c(0),op("BlockState","locals.int",2),call(1,2)],sum,12),/lazy/);
    const nested = [...args("int","int","bytes"),c(0),op("Truth","bool",4),
        op("IterateBytes.Inner","int",3,1),op("BlockResult","iteration.int",5,6)];
    await reject(plan([...prefix,call(1,2,1)],nested,12,[{name:"Inner",plan:body(sum)}]),/root/);
}

async function largeWindow() {
    const size = 4<<20, data = Buffer.alloc(size);
    data[0]=9;
    data[size-1]=73;
    const big = await load(data,[0,size]);
    const first = [...args("int","int"),c(1),op("Truth","bool",3),done(4,2)];
    const last = plan([arg("bytes"),c(size-1),c(1),op("Slice","view",1,2,3),c(0),call(4,5)],sum);
    // Canonical compiler pin for Attempt(s + (2146435071 + ByteCount(q))).
    const attempt = plan([...single,c(2146435071),op("ByteCount","int",1),op("Add","int",4,5),
        op("Add","int",3,6),op("FailureCode","int",7),c(1),op("Less","int",8,9),
        op("ValueOrDefault","int",7),op("PublishResult","result.int",8,11)],first);
    const approved = "608cec5d577335982a7290d5aa66fc00c105ec7a7f995a8269ccb16061272374";
    for (const proof of [false,true]) {
        const attempted = await GiveFrozen.bind(attempt,big,approved,{proof,maxIterations:1});
        assert.deepEqual(attempted(),{ok:false,error:1,value:null});
        const events = [];
        const opts = {proof,maxIterations:1,observeIteration:e=>events.push(e)};
        assert.equal((await bind(plan(single,first),big,opts))(),9n);
        assert.deepEqual(events.splice(0),trace(size,1));
        assert.equal((await bind(last,big,opts))(),73n);
        assert.deepEqual(events.splice(0),trace(1,1));
        assert.throws(await bind(plan(single,sum),big,opts),/quota/);
        assert.deepEqual(events.splice(0),trace(size,1));
        for (const [name,code,tail] of [
            ["Add",1n,[c(2146435071),op("ByteCount","int",1),op("Add","int",4,5),op("Add","int",3,6)]],
            ["Require",4n,[op("ByteCount","int",1),c(1048576),op("AtMost","bool",4,5),
                op("Flag","int",6),op("Require","int",7,3)]]
        ]) {
            const run = await bind(plan([...single,...tail],first),big,opts);
            if (proof) {
                const checks = run.checks.filter(c=>c.operation===name);
                assert(checks.length && checks.every(c=>!c.proven));
            }
            assert.throws(run,{code});
            assert.deepEqual(events.splice(0),name==="Require"?[]:trace(size,1));
        }
    }
}

async function main() {
    const small = await load([2,3],[0,2]), pair = await load([77,0,2,255,9,3],[1,4],[5,1]);
    for (const proof of [false,true]) await execution(proof,small,pair);
    await admission(small);
    await largeWindow();
    console.log("PASS frozen byte loops, shared captures, guarded edges, exact visits, host controls and proof");
}
main().catch(e=>{console.error(e);process.exitCode=1;});
