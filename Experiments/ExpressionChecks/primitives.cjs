// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {basename} = require('node:path');
require('../PipelineJS/scalar.js');

const plans = new Map(process.argv.slice(2).map(path => [basename(path, '.plan'), readFileSync(path)]));
assert.equal(plans.size, 14);
const fault = code => e => e.code === code;
const words = ['sbyte', 'byte', 'short', 'ushort', 'int', 'uint', 'long', 'ulong'];
for (const proof of [false, true]) {
    const load = name => GiveScalar.read(plans.get(name), {proof});
    let cases = 0;
    for (const [index, name] of words.entries()) {
        const run = load(name);
        const width = 8 << (index >> 1);
        const mask = 2n ** BigInt(width) - 1n, sign = (mask + 1n) / 2n;
        const signed = index % 2 === 0;
        const decode = n => signed && n >= sign ? n - mask - 1n : n;
        const edit = (word, i, digit) => run({type:'Edit', fields:{word, i, digit}});
        // Use strings of bits as an independent fixed-width reference.
        for (const raw of [0n, 1n, sign-1n, sign, mask-1n, mask, mask/3n]) {
            const word = decode(raw);
            const bits = raw.toString(2).padStart(width, '0');
            const parse = bits => decode(BigInt('0b' + bits));
            for (let i=0; i<width; i++) {
                const pos = width-1-i;
                const rotated = bits.slice(width-i) + bits.slice(0, width-i);
                const shifted = bits.slice(i) + '0'.repeat(i);
                for (const b of [0n,1n]) {
                    const replaced = bits.slice(0,pos) + b + bits.slice(pos+1);
                    const expected = [bits[pos], parse(replaced), word, b, word >> BigInt(i),
                        decode(raw >> BigInt(i)), parse(shifted), parse(rotated)].join(' ');
                    assert.equal(edit(word,BigInt(i),b), expected, name + ' bit ' + i);
                    cases++;
                }
            }
            for (const i of [-2147483648n,-1n,BigInt(width),2147483647n])
                assert.throws(() => edit(word,i,1n),fault(3n));
        }
        assert.throws(() => edit(signed ? sign : mask+1n,0n,0n),fault(1n));
        assert.throws(() => edit(signed ? -sign-1n : -1n,0n,0n),fault(1n));
        assert.throws(() => edit(0n,0n,2n),fault(1n));
        assert.throws(() => edit(0n,0n,true),TypeError);
        assert.throws(() => edit(0n,false,1n),TypeError);
    }
    const show = load('Character'), toChar = load('FromInt');
    for (const point of [0, 39, 65, 0x301, 0xd7ff, 0xe000, 0xffff, 0x10000, 0x1f3b8, 0x10ffff]) {
        const c = String.fromCodePoint(point);
        const order = point < 0x1f3b8 ? 0 : point === 0x1f3b8 ? 1 : 2;
        assert.equal(show(c), [order, c, point, c].join(' '));
        assert.equal(toChar(BigInt(point)), c);
    }
    for (const c of ['', 'aa', 'e\u0301', '\ud800', '\udfff', '🎸!', 65n, true])
        assert.throws(() => show(c), TypeError);
    for (const n of [-1n, 0xd800n, 0xdfffn, 0x110000n]) assert.throws(() => toChar(n),fault(5n));
    const high = load('FromWide'), square = load('Math'), chosen = load('Choice'), reverse = load('Loop');
    assert.equal(high(1n),1n);
    assert.equal(high(64n),0n);
    for (const i of [0n,65n,2n**64n-1n]) assert.throws(() => high(i),fault(3n));
    assert.equal(square(4294967295n),4294967295n**2n);
    for (const x of [2n**32n,2n**64n-1n]) assert.throws(() => square(x),fault(1n));
    assert.equal(chosen(-1n),0n);
    assert.equal(chosen(1n),1n);
    assert.throws(() => chosen(2n),fault(1n));
    for (let n=0; n<256; n++)
        assert.equal(reverse(BigInt(n)), BigInt('0b'+n.toString(2).padStart(8,'0').split('').reverse().join('')));
    assert.equal(cases,3360);
    console.log('PASS JS primitive words, Unicode, checked edits, casts, shifts and loops', {proof,cases});
}

function reject(name, change) {
    const doc = JSON.parse(plans.get(name));
    change(doc, doc.body.exports[0].plan.steps.map(s => s.activity));
    const bytes = Buffer.from(JSON.stringify(doc));
    for (const proof of [false,true]) assert.throws(() => GiveScalar.read(bytes,{proof}), /Invalid|schema/);
}
reject('Character', (_, ops) => ops.find(a => a.type === 'char' && a.name === 'Const').literal = 0xd800);
reject('FromWide', (_, ops) => ops.find(a => a.name === 'BitAtEnd').type = 'bool');
reject('Math', doc => doc.schema = 'give.scalar.v12');
reject('int', (_, ops) => ops.find(a => a.name === 'WithBit').inputs[2] = 1);
