// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
require('../PipelineJS/scalar.js');

const [distinct, guarded, packing] = process.argv.slice(2).map(name => fs.readFileSync(name));
const wrong = JSON.parse(distinct);
assert.equal(wrong.schema, 'give.scalar.v10');
wrong.schema = 'give.scalar.v9';
assert.throws(() => GiveScalar.read(Buffer.from(JSON.stringify(wrong))), /Wrong scalar schema/);
for (const proof of [false, true]) {
    const render = GiveScalar.read(distinct, {proof});
    const lazy = GiveScalar.read(guarded, {proof});
    for (const n of [-(1n<<63n), -9007199254740993n, -1n, 0n, 1n, 9007199254740993n, (1n<<63n)-1n]) {
        assert.equal(render(n), [n, n, n/2n, n%10n].join(', '));
        if (n < 0) assert.equal(lazy(n), String(n));
        else if (n === 0n) assert.throws(() => lazy(n), e => e.code === 2n);
        else assert.equal(lazy(n), String(1n/n));
    }
    const label = GiveScalar.read(packing, {proof});
    for (const n of [0,1,7,357913941]) {
        assert.deepEqual(JSON.parse(label(BigInt(n))), {label:n === 1 ? 'box' : 'boxes',pencils:6*n,empty:n === 0});
    }
    assert.throws(() => label(-1n), e => e.code === 4n);
    assert.throws(() => label(2147483647n), e => e.code === 1n);
}
console.log('PASS JS on compiled raw JSON, guarded, repeated and distinct i64 holes in both modes');
