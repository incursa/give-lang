// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
require('../PipelineJS/scalar.js');

const [elements, labels, rates, legacy, letters, linked] = process.argv.slice(2).map(file=>readFileSync(file));
for (const proof of [false, true]) {
    const read = GiveScalar.read(elements, {proof}), old = GiveScalar.read(legacy, {proof});
    let count = 0;
    for (let size = 0; size <= 8; size++) {
        const source = Uint8Array.from({length:size}, (_, i)=>200+i);
        for (const distance of [-(2**31), -1, ...Array.from({length:size+2}, (_, k)=>k), 2**31-1]) {
            for (const fromEnd of [false, true]) {
                const request = {type:'Request',fields:{source, distance:BigInt(distance), fromEnd}};
                const index = fromEnd ? size - distance : distance;
                if (index >= 0 && index < size)
                    assert.equal(read(request), BigInt(source[index]));
                else assert.throws(()=>read(request), e=>e.code===3n);
                count++;
            }
        }
    }
    assert.equal(count,162);
    assert.throws(()=>old(new Uint8Array()), e=>e.code===5n);
    const letter = GiveScalar.read(letters, {proof}), find = GiveScalar.read(linked, {proof});
    for (const source of ['', 'a', 'a🎸e\u0301\0', '🚀🎸']) {
        const scalars = [...source];
        for (const distance of [-(2**31), -1, 0, 1, 2, 3, 4, 5, 6, 2**31-1]) {
            for (const fromEnd of [false,true]) {
                const request = {type:'Request',fields:{source,distance:BigInt(distance),fromEnd}};
                const at = fromEnd ? scalars.length - distance : distance;
                if (at >= 0 && at < scalars.length) assert.equal(letter(request),scalars[at]);
                else assert.throws(()=>letter(request),e=>e.code===3n);
            }
        }
    }
    for (const needle of ['A','🎸','e','a','🚀'])
        assert.equal(find(needle),BigInt([...'A🎸eA'].indexOf(needle)));
    console.log('PASS JS 80 Unicode scalar positions and pinned ordinal search', {proof});
    const unwrap = GiveScalar.read(labels, {proof});
    assert.equal(unwrap('[café 📦]'),'café 📦');
    assert.equal(unwrap('[]'),'');
    assert.throws(()=>unwrap('x'),e=>e.code===4n);
    assert.throws(()=>unwrap(''),e=>e.code===3n);
    const run = GiveScalar.read(rates, {proof});
    const lookup = (code, data) => run({type:'Request', fields:{code:BigInt(code),
        present:Uint8Array.of(1,0,1), amounts:Uint8Array.from(data)}});
    assert.deepEqual(lookup(0,[0]),{hasValue:true,value:0n});
    assert.deepEqual(lookup(1,[]),{hasValue:false,value:null});
    assert.deepEqual(lookup(2,[0,0,42]),{hasValue:true,value:42n});
    assert.throws(()=>lookup(2,[0]),e=>e.code===3n);
    console.log('PASS JS 162 positions, old failure code, UTF-8 label and absent vs zero vs fault', {proof});
}
