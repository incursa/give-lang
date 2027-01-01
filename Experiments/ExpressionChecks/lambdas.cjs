// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

const [price,search,pick] = process.argv.slice(2).map(file => readFileSync(file));
for (const proof of [false,true]) {
    const tickets = GiveScalar.read(price, {proof});
    const find = GiveScalar.read(search, {proof});
    const select = GiveScalar.read(pick, {proof});
    for (const n of [-2147483648n,-1n,...Array.from({length:101},(_,i)=>BigInt(i)),143165576n,143165577n,2147483647n]) {
        const early = n < 0n ? 0n : n < 2n ? n : 2n;
        const regular = n > 2n ? n-2n : 0n;
        const due = 12n*early+15n*regular;
        if (due > 2147483647n) assert.throws(() => tickets(n), error => error.code === 1n);
        else assert.equal(tickets(n), due);
        assert.equal(find(n), n < 2n ? 1n : n === 2n ? 2n : 3n);
        assert.equal(select(n),n);
    }
}
console.log('PASS JS lifted locals, checked price, loop exit and partial field in both modes');
