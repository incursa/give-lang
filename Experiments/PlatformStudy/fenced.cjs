// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs');
const assert = require('node:assert/strict');
require('../PipelineJS/scalar.js');
const run = GiveScalar.read(fs.readFileSync(0));
let count = 0;
for (const state of [0n,1n,2n,3n])
for (const command of [0n,1n,2n])
for (const expectedVersion of [6n,7n,8n])
for (const expectedAttempt of command === 0n ? [0n] : [1n,2n,3n]) {
    const request = {type:'Request', fields:{state, version:7n, attempt:2n, command, expectedVersion, expectedAttempt}};
    const result = run(request);
    const accepted = expectedVersion === 7n &&
        (command === 0n ? state < 2n : state === 2n && expectedAttempt === 2n);
    assert.equal(result.type, 'Decision');
    assert.deepEqual({...result.fields}, {
        accepted, state:accepted ? [2n,3n,1n][Number(command)] : state,
        version:accepted ? 8n : 7n, attempt:accepted && command === 0n ? 3n : 2n,
        publish:accepted && command === 1n
    });
    count++;
}
const max = (1n << 63n) - 1n;
const input = {type:'Request', fields:{state:1n, version:max, expectedVersion:1n, attempt:2n, command:0n, expectedAttempt:0n}};
assert.equal(run(input).fields.accepted,false);
input.fields.expectedVersion = max;
assert.throws(() => run(input), {code:1n});
input.fields.command = 8n;
assert.throws(() => run(input), {code:4n});
console.log('PASS independent JS fenced transitions', count, 'plus dormant overflow, checked fault and contract');
