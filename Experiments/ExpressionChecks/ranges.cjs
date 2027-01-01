// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

// Read the checked plan from stdin. Use arithmetic on JS numbers for the
// expected offsets so even the most negative int cannot overflow the oracle.
const code = readFileSync(0);
const end = (distance, fromEnd) => ({type:'Endpoint', fields:{distance:BigInt(distance), fromEnd}});
for (const proof of [false, true]) {
    const run = GiveScalar.read(code, {proof});
    let valid = 0, bounds = 0;
    for (let size = 0; size <= 8; size++) {
        const source = Uint8Array.from({length:size}, (_, i) => 255 - i);
        const distances = [-(2**31), -1, ...Array.from({length:size+2}, (_, i) => i), 2**31-1];
        for (const a of distances) for (const b of distances)
        for (const x of [false,true]) for (const y of [false,true]) {
            const input = {type:'Request', fields:{source, start:end(a,x), end:end(b,y)}};
            const i = x ? size - a : a, j = y ? size - b : b;
            if (i < 0 || i > j || j > size) {
                assert.throws(() => run(input), e => e.code === 3n);
                bounds++;
            } else {
                const got = run(input);
                assert.deepEqual(got, source.slice(i,j));
                got.fill(0);
                assert(source.every((v,k) => v === 255-k));
                valid++;
            }
        }
    }
    console.log('PASS byte window', {valid, bounds, proof});
}
