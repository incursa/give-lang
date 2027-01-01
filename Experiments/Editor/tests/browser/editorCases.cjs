// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');

const faults = ['', 'Overflow', 'Division by zero', 'Index or shift out of range', 'Contract', 'Invalid scalar'];
const integer = n => Number.isInteger(n) && n >= -2147483648 && n <= 2147483647;

// Join the producer's source snapshots to checked calls by image name.
// The browser gets only source and inputs. No saved program is served.
function prepare(sources, calls) {
    assert(Array.isArray(sources) && sources.length, 'Missing source snapshots.');
    assert(Array.isArray(calls) && calls.length, 'Missing reference calls.');
    const byName = new Map(), names = new Set();
    for (const {file, source, offset} of sources) {
        assert(typeof source === 'string' && !/[\uD800-\uDFFF]/u.test(source), 'Invalid source text.');
        if (file === null) {
            assert(Number.isSafeInteger(offset) && offset >= 0 && offset <= source.length &&
                !(source[offset - 1] === '\r' && source[offset] === '\n') &&
                !(source.codePointAt(offset - 1) > 0xffff), 'Invalid refusal point.');
            continue;
        }
        assert(typeof file === 'string' && file.endsWith('.wasm') && offset === -1, 'Invalid program record.');
        assert(!names.has(file.toLowerCase()), 'Ambiguous program name ' + file);
        names.add(file.toLowerCase());
        byName.set(file, []);
    }
    for (const row of calls) {
        const {File, Arguments, Status, Expected} = row;
        const rows = byName.get(File);
        assert(rows, 'No source for ' + File);
        assert(Array.isArray(Arguments) && Arguments.every(integer) &&
            (!rows.length || Arguments.length === rows[0].Arguments.length), 'Invalid arguments for ' + File);
        assert(Number.isInteger(Status) && Object.hasOwn(faults, Status) &&
            integer(Expected) && (!Status || Expected === 0), 'Invalid reference result for ' + File);
        rows.push(row);
    }

    const edits = [], expected = [];
    const counts = {programs:0, calls:0, faults:0, refusals:0, arities:0};
    for (const [index, {source, file, offset}] of sources.entries()) {
        const inputs = [];
        edits.push({source, inputs});
        const end = source.replace(/\r\n?/g, '\n').length;
        if (file === null) {
            const parts = source.slice(0, offset).split(/\r\n?|\n/);
            const caret = parts.join('\n').length;
            const location = 'line ' + parts.length + ', column ' + (parts.at(-1).length + 1) +
                ' (UTF-16 offset ' + offset + ')';
            inputs.push(0);
            expected.push({id:'Source ' + index, location, start:caret, end:caret});
            counts.refusals++;
            continue;
        }
        const rows = byName.get(file);
        assert(rows.length, 'No checked calls for ' + file);
        const arity = rows[0].Arguments.length;
        if (arity !== 1) {
            inputs.push(0);
            expected.push({id:file, arity, start:0, end});
            counts.arities++;
            continue;
        }
        counts.programs++;
        for (const {Arguments:[input], Status, Expected} of rows) {
            inputs.push(input);
            expected.push({id:file + '(' + input + ')', value:Status ? null : String(Expected),
                diagnostic:faults[Status], start:0, end});
            counts.calls++;
            if (Status) counts.faults++;
        }
    }
    assert(counts.programs && counts.refusals, 'Expected executable and refused edits.');
    return {edits, expected, counts};
}

function verify(expected, observed) {
    assert.equal(observed.length, expected.length, 'Missing or extra observations.');
    for (const [i, row] of expected.entries()) {
        const [value, diagnostic, start, end] = observed[i];
        assert.deepEqual([start, end], [row.start, row.end], row.id + ' selection');
        if (row.location) {
            assert.equal(value, null, row.id);
            assert(diagnostic.includes(row.location), row.id + ' expected ' + row.location + ', got ' + diagnostic);
        } else if (row.arity !== undefined) {
            assert.equal(value, null, row.id);
            assert(diagnostic.includes('This main takes ' + row.arity + ' inputs.'), row.id + ' ' + diagnostic);
        } else {
            assert.deepEqual([value, diagnostic], [row.value, row.diagnostic], row.id);
        }
    }
}

module.exports = {prepare, verify};
