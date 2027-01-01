// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
require('../PipelineJS/scalar.js');

const bytes = fs.readFileSync(process.argv[2]);
const wire = JSON.parse(bytes);
const fields = Object.fromEntries(Array.from({length:64}, (_,i) => ['f'+i, BigInt(42+i)]));
const row = n => ({ type:'Row', fields:{...fields, last:{ type:'Checked', fields:{n} }} });
assert.equal(wire.schema, 'give.scalar.wide.v1');
for (const proof of [true, false]) {
    const read = GiveScalar.read(bytes, {proof});
    assert.equal(read(row(0n)), 84n);
    assert.throws(() => read(row(-1n)), /Contract/);
    const invalid = row(0n);
    invalid.fields.f63 = null;
    assert.throws(() => read(invalid), TypeError);
    assert.equal(read(row(9n)), 84n);
    for (const schema of ['give.scalar.v11', 'give.scalar.v8', 'give.scalar.wide.v2']) {
        const changed = Buffer.from(JSON.stringify({...wire, schema}));
        assert.throws(() => GiveScalar.read(changed, {proof}), /schema/i);
    }
}
console.log('PASS JS extended record, unrelated child validity, loop, rejected historical versions and reuse');
