// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

const [walk, nested, compare] = process.argv.slice(2).map(file => readFileSync(file));
for (const proof of [false, true]) {
    const read = (plan, options = {}) => GiveScalar.read(plan, {proof, ...options});
    const same = read(compare);
    for (const value of ['', 'e\u0301', 'é', 'É', 'é\0', '🎸', '🎸ä', '\0'])
        assert.equal(same(value), value === 'é');
    assert.throws(() => same('\ud800'), /surrogate|text|Unicode/i);
    for (const plan of [walk,nested]) {
        const repeat = plan === nested ? 2 : 1;
        const log = [];
        const observeIteration = e => log.push(e);
        const run = read(plan,{observeIteration});
        for (const value of ['', '\0', 'é', 'e\u0301', '🎸', 'a🎸!b', 'A!🎸', '!'+'A'.repeat(65537)]) {
            log.length = 0;
            const prefix = Array.from(value.split('!')[0]);
            const visits = prefix.length + Number(value.includes('!'));
            const sum = prefix.reduce((n, c) => n+c.codePointAt(0),0);
            assert.equal(run(value),BigInt(sum * repeat));
            const outer = log.filter(e => e.count === -1);
            assert.equal(outer.length,visits+2);
            assert.equal(outer[0].phase,'open');
            assert.equal(outer.at(-1).phase,'close');
            assert.equal(outer.at(-1).visits,visits);
            assert.equal(log.filter(e => e.phase === 'visit').length,visits + (repeat === 2 ? 2*prefix.length : 0));
            assert.equal(log.filter(e => e.phase === 'open').length,log.filter(e => e.phase === 'close').length);
        }
        const maxIterations = repeat === 2 ? 7 : 3;
        assert.equal(read(plan,{maxIterations})('A🎸!x'),BigInt(127993 * repeat));
        log.length = 0;
        assert.throws(() => read(plan,{maxIterations:maxIterations-1,observeIteration})('A🎸!x'),/quota/);
        assert.equal(log.at(-1).phase,'close');
        // The nested updates are lazy. The outer break can therefore close
        // the text first, leaving the final accumulator to demand its steps.
        assert.deepEqual(log.filter(e=>e.phase==='close').map(e=>[e.count,e.visits]),
            repeat === 1 ? [[-1,2]] : [[-1,3],[2,2],[2,1]]);
        const stop = new AbortController();
        log.length = 0;
        const cancel = read(plan,{signal:stop.signal,observeIteration(e) {
            log.push(e);
            if (e.phase === 'visit' && (repeat === 1 || e.count === 2)) stop.abort();
        }});
        assert.throws(() => cancel('🎸ab'),e => e.name === 'AbortError');
        assert.equal(log.filter(e => e.phase === 'close').length,repeat);
        assert.deepEqual(log.filter(e=>e.phase==='close').map(e=>[e.count,e.visits]),
            repeat === 1 ? [[-1,1]] : [[-1,3],[2,1]]);
    }
    assert.equal(read(walk)('a'.repeat(65537)),97n*65537n);
    for (const plan of [walk, nested, compare])
        assert.throws(() => read(Buffer.from(plan.toString().replace('give.scalar.v14','give.scalar.v13'))),/schema/);
    for (const op of ['IterateBytes.', 'Iterate.'])
        assert.throws(() => read(Buffer.from(walk.toString().replace('IterateText.',op))),/Invalid scalar/);
    console.log('PASS JS text comparison and loops, both state shapes, exact visits, quota, abort and labels',proof);
}
