// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
require('../PipelineJS/scalar.js');

const cases = JSON.parse(fs.readFileSync(0, 'utf8'));
for (const path of process.argv.slice(2)) {
    for (const proof of [false, true]) {
        const inspect = GiveScalar.read(fs.readFileSync(path), {proof});
        for (const [input, expected] of cases) assert.equal(inspect(BigInt(input)), expected);
    }
}
console.log('PASS', cases.length, 'inspect cases per plan and JS mode');
