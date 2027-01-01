// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run with node Experiments/Editor/tests/linkedLocations.cjs. Synthetic wire
// fixtures only. File/session authority belongs to the live editor selection.
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {hash, integer, locate} = require('../client/linkedLocations');

const sha = data => createHash('sha256').update(data).digest('hex');
assert.equal(hash('abc'), 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad');
for (const n of ['0','1','-1','2147483647','-2147483648']) assert.equal(integer(n),true,n);
for (const n of ['','-0','+1','01','-01',' 1','1\n','1.0','1e0','１','2147483648','-2147483649',
    0,1,false,null,undefined,['1']]) assert.equal(integer(n),false,String(n));

// Local offsets, not positions in the merged plan. The CRLF is [4,6),
// the ruler [8,10). All first expressions start at offset 13, column 8.
const texts = ['// C\r\n/*📐*/ Read(n) - Read(n + 5)',
               '// A\r\n/*📐*/ Narrow(t)',
               '// B\r\n/*📐*/ Cast(n)'];
const bytes = Buffer.from('\uFEFF' + texts[0]);
assert.equal(hash(bytes),sha(bytes));
assert.notEqual(hash(bytes),hash(texts[0])); // raw BOM vs decoded source
assert.equal(hash(texts[0]),sha(Buffer.from(texts[0])));
assert.notEqual(hash(texts[0]),hash(texts[0].replace('\r\n','\n')));

const identity = {input:'5', sourceSha256:sha(bytes), manifestSha256:sha('project'), moduleSha256:sha('pin')};
const span = (document,start,length) => ({document,start,length,line:2,column:start-5,endLine:2,endColumn:start+length-5});
const site = (document,column,endColumn) => ({document,line:2,column,endLine:2,endColumn});
const operation = (slot,operation,value,phase='value') => ({
    function:'main', iteration:-1, slot, operation, phase, value, proven:false,
    fields:null, handledBy:null, caught:null
});
function wire() {
    return {
        schema:'give.linked-trace.v1', entry:'Example.Reader.main', ...identity,
        sources:texts.map(sha), planSha256:sha('linked plan'),
        resultSlot:4, output:'-9', failure:null,
        origins:[
            [span(0,13,7),span(2,13,7),span(1,13,9)],
            [span(0,28,5)],
            [span(0,23,11),span(2,13,7),span(1,13,9)],
            [span(0,13,21)]
        ],
        events:[operation(1,'Narrow','329'),operation(2,'Add','10'),
            operation(3,'Narrow','338'),operation(4,'Sub','-9')],
        truncated:false, activationTruncated:false, eventActivations:[1,1,1,1],
        activations:[{method:'main',parent:null,slot:null,iteration:null}]
    };
}

const read = raw => locate(raw,identity,texts);
const raw = wire();
const linked = read(raw);
assert.deepEqual(raw,wire());
assert.deepEqual(linked.events.map(e => [e.document,e.column,e.endColumn,e.value,e.propagated]),
    [[1,8,17,'329',false],[0,23,28,'10',false],[1,8,17,'338',false],[0,8,29,'-9',false]]);
for (const [i,caller] of [[0,site(0,8,15)],[2,site(0,18,29)]]) {
    const sites = linked.events[i].sites;
    assert.deepEqual(sites,[caller,site(2,8,15),site(1,8,17)]);
    assert(Object.isFrozen(sites) && sites.every(Object.isFrozen));
}
raw.origins[0][0].column = 99;
assert.equal(linked.events[0].sites[0].column,8);

// A returned slot can be memoized earlier. A library result needs no
// invented caller settlement. Event order need not be slot order.
const memo = wire();
memo.resultSlot = 1;
memo.output = '329';
assert.equal(read(memo).output,'329');
const reordered = wire();
[reordered.events[0],reordered.events[1]] = [reordered.events[1],reordered.events[0]];
assert.deepEqual(read(reordered).events.map(e => e.slot),[2,1,3,4]);
memo.events.length = memo.eventActivations.length = 1;
assert.equal(read(memo).events.at(-1).document,1);

function failed() {
    const t = wire();
    t.output = null;
    t.failure = 'Overflow';
    t.events = [operation(1,'Narrow','Overflow','fault'),operation(4,'Sub','Overflow','fault')];
    t.eventActivations = [1,1];
    return t;
}
assert.deepEqual(read(failed()).events.map(e => [e.slot,e.document,e.propagated]),
    [[1,1,false],[4,0,true]]); // no visit to the second caller

// A caught fault adjacent to a failing fallback must not swallow its
// origin, even when both failures have exactly the same name.
const nested = failed();
nested.events[0].handledBy = 'Recover';
nested.events.splice(1,0,operation(2,'Add','Overflow','fault'),
    {...operation(3,'Recover','Overflow','fault'),caught:'Overflow'});
nested.eventActivations = [1,1,1,1];
assert.deepEqual(read(nested).events.map(e => e.propagated),[false,false,true,true]);
const recovered = wire();
recovered.events[0] = {...operation(1,'Narrow','Overflow','fault'),handledBy:'Attempt'};
recovered.events[1] = {...operation(2,'ValueOrDefault','329'),caught:'Overflow'};
assert(read(recovered).events.every(e => !e.propagated));

const mismatch = /Linked trace does not match/;
function reject(change, fixture=wire) {
    const t = fixture();
    change(t);
    assert.throws(() => read(t),mismatch,String(change));
}
for (const k of ['input','sourceSha256','manifestSha256','moduleSha256']) {
    reject(t => { delete t[k]; });
    assert.throws(() => locate(wire(),{...identity,[k]:undefined},texts),mismatch,k);
    assert.throws(() => locate(wire(),{...identity,[k]:k==='input'?'6':sha('other')},texts),mismatch,k);
}
for (const k of ['entry','schema','planSha256','sources','resultSlot','output','failure'])
    reject(t => { delete t[k]; });
reject(t => { t.planSha256 = 'F'.repeat(64); });
reject(t => { t.sources.reverse(); });
reject(t => { t.sources.pop(); });
reject(t => { t.sources[0] = identity.sourceSha256; });
assert.throws(() => locate(wire(),identity,[texts[0],texts[2],texts[1]]),mismatch);
for (const i of [0,1,2]) {
    const edit = texts.slice();
    edit[i] = edit[i].replace(' ', '\t');
    assert.throws(() => locate(wire(),identity,edit),mismatch);
}

for (const change of [
    t => { t.truncated = true; }, t => { t.activationTruncated = true; },
    t => { t.activations.push(t.activations[0]); }, t => { t.origins[0] = []; },
    t => { t.events[0].slot = 0; }, t => { t.events[1].slot = 5; },
    t => { t.resultSlot = 0; }, t => { t.resultSlot = 1; }, t => { t.output = '-8'; },
    t => { t.output = t.events[3].value = '2147483648'; },
    t => { t.events.push({...t.events[3],value:'42'}); t.eventActivations.push(1); },
    t => { t.events[0]=operation(1,'Narrow','Overflow','fault'); },
    t => { t.events[3].phase = 'skipped'; }
]) reject(change);
for (const change of [
    t => { t.resultSlot=2; },
    t => { delete t.failure; t.events.forEach(e=>delete e.value); },
    t => { t.failure = 'Bounds'; }, t => { t.output = '0'; },
    t => { t.events[0].value = 'Bounds'; }, t => { t.events[1].phase = 'value'; },
    t => { t.events[1].handledBy = 'Recover'; }
]) reject(change,failed);

// Test each boundary independently. The split positions agree numerically
// with their line and column and would pass a plain range check.
const multiline = {document:0,start:0,length:10,line:1,column:1,endLine:2,endColumn:5};
const across = wire();
across.origins[0][0] = multiline;
assert.equal(read(across).events[0].sites[0].endLine,2);
for (const invalid of [
    {document:-1},{document:3},{document:1.5},{start:-1},{length:0},{length:0.5},
    {line:1},{column:7},{endLine:3},{endColumn:14},{start:34,length:1,column:29,endColumn:30},
    {...multiline,start:5,column:6,length:5}, // inside CRLF
    {...multiline,length:5,endLine:1,endColumn:6},
    span(0,9,1),span(0,8,1) // inside a surrogate pair
]) reject(t => { Object.assign(t.origins[0][0],invalid); });
reject(t => { t.origins[2][2].column++; },failed); // even an unvisited slot

// Editable inputs have exactly two real sources. The raw library
// hash cannot be replaced with the decoded-text hash or a module pin.
const pair=texts.slice(0,2);
const saved={...identity,moduleSha256:null,librarySha256:sha('\uFEFF'+pair[1]),libraryManifestSha256:null};
const live={...wire(),...saved,schema:'give.linked-trace.v2',sources:pair.map(sha)};
live.origins=live.origins.map(chain=>chain.filter(s=>s.document!==2));
assert.equal(locate(live,saved,pair).events[0].document,1);
for (const change of [
    {schema:'give.linked-trace.v1'}, {librarySha256:sha(pair[1])},
    {libraryManifestSha256:sha('extra')}, {libraryManifestSha256:undefined},
    {moduleSha256:sha('pin')}, {librarySha256:null}, {sources:texts.map(sha)}
]) assert.throws(()=>locate({...live,...change},saved,pair));
assert.throws(()=>locate(live,identity,pair));
assert.throws(()=>locate({...wire(),librarySha256:saved.librarySha256},identity,texts));
assert.throws(()=>locate(wire(),{...identity,librarySha256:saved.librarySha256},texts));
console.log('PASS linked locations: ordered sources, UTF-16 spans, identity, results and fault chains');
