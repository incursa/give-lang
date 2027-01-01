// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

const [count, near, scan, twice, old, many] = process.argv.slice(2).map(file => readFileSync(file));
for (const proof of [false,true]) {
    const read = (plan, options = {}) => GiveScalar.read(plan, {proof,...options});
    const sum = read(count), overflow = read(near), fold = read(old);
    for (const bound of [-2147483648n,-1n,0n,1n,100n,65536n,65537n,1000000n]) {
        assert.equal(sum(bound),bound < 0n ? 0n : 5n * bound);
        if (bound >= 0n && bound <= 65536n) assert.equal(fold(bound),sum(bound));
        else assert.throws(() => fold(bound),e => e.code === 3n);
    }
    assert.equal(overflow(65536n),2147483647n);
    assert.throws(() => overflow(65537n),e => e.code === 1n);
    assert.equal(read(many)(1n),63n);
    const passes = read(twice, {maxIterations:3});
    for (let i = 0; i < 2; i++) {
        assert.equal(passes(1n),6n);
        assert.throws(() => passes(2n),/quota/);
    }
    assert.throws(() => read(count,{maxIterations:-1}));
    assert.throws(() => read(count,{maxIterations:0.5}));

    const input = (quantities,packSize) => ({type:'Order',fields:{quantities,packSize}});
    const events = [];
    const walk = read(scan, {observeIteration:e=>events.push(e)});
    const alphabet = [0,2,3,254,255];
    let cases = 0;
    for (let length=0;length<=3;length++) for (let code=0;code<5**length;code++)
    for (const pack of [0n,4n,200n]) {
        const data = Uint8Array.from({length},(_,i) => alphabet[Math.floor(code/5**i)%5]);
        let expected = 0n, error = 0n, visits = 0;
        for (const n of data) {
            visits++;
            if (n === 0) continue;
            if (n === 255) break;
            if (n === 254) { error = 4n; break; }
            if (pack === 0n) { error = 2n; break; }
            expected += (120n/pack)*BigInt(n);
        }
        events.length = 0;
        if (error) assert.throws(() => walk(input(data,pack)),e => e.code === error);
        else assert.equal(walk(input(data,pack)),expected);
        assert.equal(events.length,visits+2);
        assert.equal(events[0].phase,'open');
        assert.deepEqual(events.at(-1),{phase:'close',visits,count:length,step:events[0].step});
        cases++;
    }
    for (const limit of [1,65536,65537]) {
        const bytes = new Uint8Array(65537).fill(2);
        bytes[limit-1] = 255;
        const prefix = read(scan,{maxIterations:limit});
        assert.equal(prefix(input(bytes,4n)),60n * BigInt(limit-1));
        bytes[limit-1] = 2;
        if (limit < bytes.length) assert.throws(() => prefix(input(bytes,4n)),/quota/);
        else assert.equal(prefix(input(bytes,4n)),60n*65537n);
    }

    const control = new AbortController();
    const canceled = read(count,{signal:control.signal,observeIteration:e=>{
        events.push(e);
        if (e.phase === 'visit' && e.visits === 2) control.abort();
    }});
    events.length = 0;
    assert.throws(() => canceled(99n),e=>e.name==='AbortError');
    assert.deepEqual(events.map(e=>e.phase),['open','visit','visit','close']);
    assert.throws(() => canceled(0n),e=>e.name==='AbortError');
    assert.equal(events.length,4);
    const bad = mutate => {
        const doc = JSON.parse(scan);
        const [main,step] = doc.body.exports;
        const ops = body => body.plan.steps.map(s=>s.activity);
        mutate(doc,ops(main),ops(step));
        assert.throws(() => read(Buffer.from(JSON.stringify(doc))));
    };
    bad(doc=>doc.schema='give.scalar.v10');
    bad((_,main)=>main.find(a=>a.name.startsWith('IterateBytes.')).inputs.pop());
    bad((_,main)=>main.find(a=>a.name.startsWith('IterateBytes.')).name='Iterate.Missing');
    bad((_,main,step)=>step.at(-1).type='iteration.long');
    bad((_,main,step)=>step.at(-1).inputs[0]=1);
    bad((_,main,step)=>step[2].literal=1);
    console.log('PASS JS loops',proof?'guided':'checked',cases,'orders, million additions, overflow, stop, quota, cancellation and wire controls');
}
