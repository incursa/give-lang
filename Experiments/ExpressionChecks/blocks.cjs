// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

const [seeds,orders,exits,lazy,shared] = process.argv.slice(2).map(file => readFileSync(file));
for (const proof of [false,true]) {
    const read = (plan,settings) => GiveScalar.read(plan,{proof,...settings});
    const fibonacci = read(seeds);
    let first = 0n, second = 1n;
    for (let i = 0n; i <= 46n; i++) {
        assert.equal(fibonacci(i),first);
        [first,second] = [second,first+second];
    }
    assert.throws(() => fibonacci(47n),e => e.code === 1n);
    assert.equal(fibonacci(-2147483648n),0n);
    const sum = read(orders);
    for (let i = 0n; i <= 30n; i++)
        assert.equal(sum(i),i < 2n ? 0n : 5n * (i * (i+1n) / 2n - 1n));
    const select = read(lazy);
    assert.equal(select(0n),0n);
    assert.equal(select(29n),29n);
    assert.throws(() => select(2n),e => e.code === 2n);
    assert.equal(read(shared)(0n),1n);
    assert.throws(() => read(shared)(1n), e => e.code === 1n);
    // The early return crosses two loops. Each admitted visit, including
    // the one that returns, spends exactly one unit of the same allowance.
    for (const limit of [4,5]) {
        const events = [];
        const walk = read(exits,{maxIterations:limit,observeIteration:e=>events.push(e)});
        if (limit === 5) assert.equal(walk(2147483647n),102n);
        else assert.throws(()=>walk(2147483647n),/quota/);
        assert.equal(events.filter(e=>e.phase==='visit').length,limit);
        assert.deepEqual(events.slice(-2).map(e=>e.phase),['close','close']);
        assert.equal(events.at(-1).step, events[0].step);
        assert.notEqual(events.at(-2).step, events[0].step);
        assert.equal(walk(0n),0n);
    }
    const control = new AbortController(), events = [];
    const stop = read(exits,{signal:control.signal,observeIteration:e=>{
        events.push(e);
        if (e.phase === 'visit' && e.step !== events[0].step) control.abort();
    }});
    assert.throws(() => stop(100n),e=>e.name==='AbortError');
    assert.deepEqual(events.map(e=>e.phase),['open','visit','open','visit','close','close']);
    const bad = (payload,mutate) => {
        const doc = JSON.parse(payload);
        const ops = doc.body.exports.map(body=>body.plan.steps.map(s=>s.activity));
        mutate(doc,...ops);
        assert.throws(() => read(Buffer.from(JSON.stringify(doc))));
    };
    bad(seeds, doc=>doc.schema='give.scalar.v11');
    bad(seeds, (_,main)=>main.at(-1).name='BlockField.00');
    bad(seeds, (_,main)=>main.at(-1).name='BlockField.2');
    bad(seeds, (_,main)=>main.at(-1).type='bool');
    bad(seeds, (_,main)=>main[3].inputs.pop());
    bad(seeds, (_,main)=>main[3].type='locals.int.view');
    bad(seeds, (_,main,step)=>step.at(-1).name='IterationResult');
    bad(seeds, (_,main,step)=>step.at(-1).inputs.reverse());
    bad(orders, (_,main,step)=>step.find(a=>a.name.startsWith('Iterate.')).name=main.find(a=>a.name.startsWith('Iterate.')).name);
    bad(orders, (_,main,step)=>step.at(-1).name='IterationResult');
    console.log('PASS JS blocks',proof?'guided':'checked','lazy pair, overflow, common fold, nested return, quota, cancellation, 10 malformed models');
}
