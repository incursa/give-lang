// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
require('../PipelineJS/scalar.js');

const run = GiveScalar.read(fs.readFileSync(process.argv[2]));
const cases = JSON.parse(fs.readFileSync(0, 'utf8')).cases;
const codes = {Contract:4n, Overflow:1n};
for (const {input, value, failure} of cases) {
    if (failure) assert.throws(() => run(BigInt(input)), {name:'RangeError', code:codes[failure]});
    else assert.equal(run(BigInt(input)), BigInt(value));
}
console.log('PASS independent JS booklet application ·', cases.length, 'results and failures');
