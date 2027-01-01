// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');
const [penny,forward] = process.argv.slice(2).map(file => readFileSync(file));
for (const proof of [false,true]) {
    const difference = GiveScalar.read(penny, {proof});
    // Signed halves round to the even neighbor. The difference depends
    // only on the residue modulo four while both intermediate sums fit.
    for (let n=-1024n;n<=1024n;n++) {
        const residue = (n%4n+4n)%4n;
        assert.equal(difference(n),residue===1n ? 1n : residue===3n ? -1n : 0n);
    }
    for (const n of [1073741824n, -1073741825n, 2147483647n, -2147483648n])
        assert.throws(()=>difference(n), e=>e.code===1n);
    const ignore = GiveScalar.read(forward,{proof});
    assert.equal(ignore(0n),0n);
    assert.equal(ignore(-1n),3n);
    assert.throws(()=>ignore(2147483647n), e=>e.code===1n);
}
console.log('PASS JS half-even prices, intermediate overflows, required payload and dormant neighbors');
