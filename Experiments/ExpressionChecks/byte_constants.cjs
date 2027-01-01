// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../Text/browser.js');
require('../PipelineJS/scalar.js');
require('../PlanBrowser/browser.js');

const [graph, wasm, ...plans] = process.argv.slice(2).map(path => readFileSync(path));
const bytes = Uint8Array.of(0,255,65);
const mutations = [
    a => a.bytes = 'AB==', a => a.bytes = 'AP9B ', a => a.bytes = null, a => delete a.bytes,
    a => a.text = 'wrong type', a => a.literal = 1, a => a.type = 'text',
    a => a.bytes = Buffer.alloc(1048577).toString('base64')
];
const data = doc => doc.exports[0].plan.steps[0].activity;
for (const proof of [false,true]) {
    const [raw,choice,last,walk,share,mix,join] = plans.map(p=>GiveScalar.read(p,{proof}));
    const bad = doc => assert.throws(()=>GiveScalar.read(Buffer.from(JSON.stringify(doc)),{proof}));
    const throws = (fn,code)=>assert.throws(fn,e=>e.code===code);
    assert.deepEqual(raw(),bytes);
    raw().fill(99);
    assert.deepEqual(raw(),bytes);
    choice(0n).fill(42);
    assert.deepEqual(choice(1n),Uint8Array.of(1,255,65));
    assert.deepEqual(choice(0n),bytes);
    throws(()=>choice(256n),1n);
    for (const i of [1n,2n,3n]) assert.equal(last(i),BigInt(bytes[3-Number(i)]));
    for (const i of [0n,4n,-2147483648n]) throws(()=>last(i),3n);
    assert.deepEqual([0n,65n,-1n].map(n=>walk(n)),[0n,255n,320n]);
    assert.deepEqual([0n,3n].map(n=>share(n)),[0n,320n]);
    throws(()=>share(4n),3n);
    assert.deepEqual([0n,1n,-1n].map(n=>mix(n)),[0n,255n,-1n]);
    for (const c of ['\0','🎸','Z','\u{10ffff}']) assert.equal(join(c),c+'00ff41'+c);
    for (const change of mutations) {
        const doc = JSON.parse(plans[0]);
        change(data(doc.body));
        bad(doc);
    }
    const outer = JSON.parse(plans[0]);
    outer.schema = 'give.scalar.v14';
    bad(outer);
    const inner = JSON.parse(plans[0]);
    inner.body.schema = 'monad.computation.v3';
    bad(inner);
    console.log('PASS JS byte constants, detached results, loops, bounds, recovery, char concatenation, invalid plans',proof);
}

(async()=>{
    const doc = JSON.parse(graph);
    const run = d => runPlan(d,wasm,'Binary.Test',[]);
    const out = await run(doc);
    assert.equal(out.success,true);
    assert.deepEqual(out.result,bytes);
    out.result.fill(42);
    assert.deepEqual((await run(doc)).result,bytes);
    assert.equal(data(doc).bytes,'AP9B');
    const old = structuredClone(doc);
    old.schema = 'monad.computation.v3';
    await assert.rejects(run(old));
    for (const change of mutations) {
        const other = structuredClone(doc);
        const extra = structuredClone(other.exports[0]);
        extra.name = 'Binary.Unused';
        other.exports.push(extra);
        change(extra.plan.steps[0].activity);
        await assert.rejects(run(other));
    }
    console.log('PASS hybrid browser admission, including malformed bytes in an unselected export');
})().catch(error=>{ console.error(error); process.exitCode = 1; });
