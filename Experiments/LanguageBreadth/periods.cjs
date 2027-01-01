// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run the CLI program using the independent scalar reader. A request is
// frozen to expose accidental mutation when the original is read again.
const assert = require('node:assert/strict');
const fs = require('node:fs');
require('../PipelineJS/scalar.js');

const [, , plan, intermediate, vectors] = process.argv;
const cases = JSON.parse(fs.readFileSync(vectors));
for (const proof of [true, false]) {
    const change = GiveScalar.read(fs.readFileSync(plan), {proof});
    const twoSteps = GiveScalar.read(fs.readFileSync(intermediate), {proof});
    for (const {input, expected} of cases) {
        const fields = Object.fromEntries(Object.entries(input.fields).map(([k, v]) => [k, BigInt(v)]));
        const request = Object.freeze({type:'Request', fields:Object.freeze(fields)});
        for (const [apply, invalid] of [[change, !expected], [twoSteps, !expected || fields.newStart > fields.end]]) {
            if (invalid) {
                assert.throws(() => apply(request), error => error.code === 4n);
            } else {
                const result = apply(request);
                assert.equal(result.type, 'Change');
                assert.deepEqual(Object.keys(result.fields).sort(), Object.keys(expected.fields).sort());
                for (const [key, value] of Object.entries(expected.fields)) {
                    assert.equal(result.fields[key], BigInt(value), key);
                }
            }
        }
    }
}
console.log('PASS JavaScript Period updates, ' + cases.length + ' requests, both constructions and proof modes');
