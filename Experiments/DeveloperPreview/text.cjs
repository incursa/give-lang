// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Load only precompiled scalar plans and the same fixtures a Give author edits.
// The independent runner never sees the Give sources or the CLR evaluator.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
require('../PipelineJS/scalar.js');

const root = process.argv[2];
const stringify = x => JSON.stringify(x, (_, v) => typeof v === 'bigint' ? String(v) : v);
function observe(name) {
    const bytes = fs.readFileSync(path.join(root, name + '.json'));
    const programs = [false, true].map(proof => GiveScalar.read(bytes, {proof}));
    const fixtures = JSON.parse(fs.readFileSync(
        path.join(__dirname, '../../examples/learn', name + '.gv.tests.json'), 'utf8'));
    for (const run of programs) {
        for (const {input, value} of fixtures.cases)
            assert.deepEqual(JSON.parse(stringify(run(input))), value, name + ' ' + JSON.stringify(input));
        assert.throws(() => run('\ud800'), name + ' accepted an unpaired surrogate');
    }
    return (input, expected) => {
        for (const run of programs) assert.deepEqual(run(input), expected, name + ' ' + JSON.stringify(input));
    };
}

const list = observe('GuestList');
const size = observe('TextSize');
const last = observe('LastScalar');
const pieces = ['', 'Z', 'a', '🎸', '\ue000', 'e\u0301', 'é', '\n', '\r', '\u0085',
    '\u00a0', '\ufeff', '\0', ' ', '👩\u200d💻'];
let count = 0;
for (const a of pieces) for (const b of pieces) for (const c of pieces) {
    const input = a + b + c;
    const names = input.split(/\r\n?|\n/).map(x => x.trim()).filter(x => x.length);
    const scalars = Array.from(input);
    list(input, Array.from(new Set(names)).sort().join('\n'));
    size(input, {type:'Size', fields:{
        utf16Units:BigInt(input.length),
        scalars:BigInt(scalars.length),
        utf8Bytes:BigInt(Buffer.byteLength(input, 'utf8'))
    }});
    last(input, scalars.at(-1) ?? '');
    ++count;
}
console.log('PASS independent JS text, saved examples and', count, 'inputs in both modes');
