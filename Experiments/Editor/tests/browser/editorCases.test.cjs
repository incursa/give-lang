// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {test} = require('node:test');
const {prepare, verify} = require('./editorCases.cjs');

const program = {source:'ok', file:'one.wasm', offset:-1};
const bad = {source:'/*🎸*/\r\n\tbad', file:null, offset:9};
const call = {File:'one.wasm', Arguments:[7], Status:0, Expected:10};
const arity = {source:'many', file:'two.wasm', offset:-1};
const plan = () => prepare([program, bad, arity], [
    call, {File:'two.wasm', Arguments:[1,2], Status:0, Expected:3},
    {File:'one.wasm', Arguments:[0], Status:2, Expected:0}
]);
const observations = () => [
    ['10','',0,2], [null,'Division by zero',0,2],
    [null,'Invalid Give at line 2, column 2 (UTF-16 offset 9)',8,8],
    [null,'Use int main(int). This main takes 2 inputs.',0,4]
];

test('only source and inputs go to the page, with separate checks for faults, arity and points', () => {
    const {edits, expected, counts} = plan();
    assert.deepEqual(edits, [
        {source:'ok', inputs:[7,0]}, {source:bad.source, inputs:[0]}, {source:'many', inputs:[0]}
    ]);
    assert.deepEqual(counts, {programs:1, calls:2, faults:1, refusals:1, arities:1});
    verify(expected, observations());
});

test('missing or ambiguous references cannot supply an expected result', () => {
    assert.throws(() => prepare([], [call]), /Missing source/);
    assert.throws(() => prepare([program, bad], []), /Missing reference/);
    assert.throws(() => prepare([program, bad, arity], [call]), /No checked calls/);
    assert.throws(() => prepare([program, bad], [{...call, File:'other.wasm'}]), /No source/);
    assert.throws(() => prepare([program], [call]), /executable and refused/);
    for (const file of ['one.wasm', 'ONE.wasm'])
        assert.throws(() => prepare([program, bad, {...arity, file}], [call]), /Ambiguous/);
    assert.throws(() => prepare([program, bad], [call, {...call, Arguments:[]}]), /Invalid arguments/);
    for (const invalid of [{Arguments:[1.5]}, {Arguments:[2147483648]}, {Expected:null},
        {Status:1}, {Status:6, Expected:0}, {Status:'0'}])
        assert.throws(() => prepare([program, bad], [{...call,...invalid}]), /Invalid/);
});

test('a malformed reference point cannot become the expected caret', () => {
    for (const offset of [null, -1, 0.5, 3, 7, 13])
        assert.throws(() => prepare([program, {...bad, offset}], [call]), /Invalid refusal/);
    assert.throws(() => prepare([program, {...bad,source:'\uD800'}], [call]), /Invalid source/);
    assert.throws(() => prepare([{...program,offset:0}, bad], [call]), /Invalid program/);
});

test('the replay detects a stale value, wrong fault, shifted caret and missing observations', () => {
    const {expected} = plan();
    for (const [i, column, value] of [
        [0,0,'11'], [0,1,'old'], [1,0,'0'], [1,1,'Overflow'], [1,2,1],
        [2,1,'line 2, column 2 (UTF-16 offset 8)'], [2,2,9], [2,3,9],
        [3,1,'This main takes 0 inputs.'], [3,3,0]
    ]) {
        const edited = observations();
        edited[i][column] = value;
        assert.throws(() => verify(expected, edited), assert.AssertionError);
    }
    assert.throws(() => verify(expected, observations().slice(1)), /Missing or extra/);
});
