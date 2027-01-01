// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs');
const assert = require('node:assert/strict');
require('../PipelineJS/scalar.js');

const app = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const part = app.parts.find(p => p.name === 'Delay.Decode');
const read = GiveScalar.read(Buffer.from(JSON.stringify(part.plan)));
const cases = JSON.parse(fs.readFileSync(0,'utf8'));
for (const [raw, supplied, error, ticks] of cases) {
    assert.deepEqual(read(raw), {
        type:'Delay', fields:{supplied, error:BigInt(error), ticks:BigInt(ticks)}
    }, raw);
}
console.log('PASS independent JS reminder parser, typed outcomes and owned publication · ' + cases.length);
