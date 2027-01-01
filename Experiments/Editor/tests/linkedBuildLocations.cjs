// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Synthetic linked-build wire, based on the Square CLI recordings. Run with
// node Experiments/Editor/tests/linkedBuildLocations.cjs. No workspaces or launches.
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {locateBuild} = require('../client/linkedLocations');
const hash = text => createHash('sha256').update(text).digest('hex');

function square(pin=false, bad=false) {
    const input = bad ? '50000' : '5', value = bad ? 'Overflow' : '25';
    const gap = ' '.repeat(bad ? 5 : 3);
    const caller = ['namespace Learn;', 'import MathTools;', 'import Give.Console;', '',
        'private const int Baseline = Square('+input+');', '', 'public serial int main()', '{',
        '    Console.Write("Number? ");', '    int input = ParseInt(Console.ReadLine());',
        '    var live = Square(input);', '    Console.WriteLine("Total: " + (Baseline + live));',
        '    return 0;', '}', ''].join('\r\n');
    const library = ['namespace MathTools;', '//  📐XY', 'public int Square(int n)', '{',
        '                      return n'+gap+'*'+gap+'n;', '}', ''].join('\r\n');

    // Both spans have identical UTF-16 coordinates even at the end.
    const length = bad ? 13 : 9;
    const init = {document:0,start:90,length,line:5,column:30,endLine:5,endColumn:30+length};
    assert.equal(caller.slice(90,90+length),'Square('+input+')');
    assert.equal(library.slice(90,90+length),'n'+gap+'*'+gap+'n');
    const event = (operation,slot,value,origin='evaluation') => ({
        function:'Baseline',iteration:-1,slot,operation,phase:'value',value,line:5,column:30,
        initializer:'Baseline',evaluator:'BuildConstant',origin,operands:null,
        site:{...init},initializerSite:{...init}
    });
    const events = [
        {...event('Const',1,input),column:37,site:{...init,start:97,column:37,length:input.length,endColumn:37+input.length}},
        {...event('Mul',2,value),function:'Square',phase:bad?'fault':'value',
            operands:input+', '+input,site:{...init,document:1}}
    ];
    if (bad) events.push({...event('Diagnostic',0,'GV2015','diagnostic'),phase:'fault'});
    else events.push(event('call.MathTools.Square',2,value),event('Freeze',0,value,'frozen result'));

    // Both saved files are Exercise.gv, in different directories.
    const project = {schema:'give.project.v3',source:'Exercise.gv'};
    const identity = {sourceSha256:hash(caller),manifestSha256:hash(JSON.stringify(project)),
        librarySha256:pin ? null : hash(library),
        libraryManifestSha256:pin ? null : hash(JSON.stringify(project,null,2)),
        moduleSha256:pin ? hash('module') : null};
    const texts = [caller,library];
    const trace = {schema:'give.linked-build.v1',stage:'compiler',success:!bad,truncated:false,
        ...identity,sources:texts.map(hash),events,
        diagnostic:bad ? {code:'GV2015',line:5,column:30,site:{...init}} : null};
    return {trace,identity,texts};
}

const read = ({trace,identity,texts}) => locateBuild(trace,identity,texts);
function reject(change,pin=false,bad=false) {
    const f = square(pin,bad);
    change(f.trace,f.identity,f.texts);
    assert.throws(()=>read(f),/Linked trace does not match/,String(change));
}

for (const pin of [false,true]) {
    const f = square(pin);
    Object.assign(f.trace.events[1].site,{path:'other.gv',sourceReference:7});
    const {events} = read(f);
    assert.deepEqual(events[1].site,{document:1,line:5,column:30,endLine:5,endColumn:39});
    assert.deepEqual(events[3].sites,[events[3].site]);
    assert.deepEqual(events.map(e=>[e.slot,e.document,e.column,e.endColumn,e.value]),
        [[1,0,37,38,'5'],[2,1,30,39,'25'],[2,0,30,39,'25'],[0,0,30,39,'25']]);
    assert.deepEqual(events[1].sites.map(s=>s.document),[0,1]);
    assert.equal(events[1].initializerSite.document,0);
    const failed = read(square(pin,true));
    assert.deepEqual(failed.events.map(e=>[e.document,e.operation,e.value]),
        [[0,'Const','50000'],[1,'Mul','Overflow'],[0,'Diagnostic','GV2015']]);
    assert.deepEqual(failed.diagnostic.site,failed.events[2].site);
    assert(Object.isFrozen(failed.diagnostic.site));
    for (const key of Object.keys(square(pin).identity)) {
        reject(t=>{ delete t[key]; },pin);
        reject((t,id)=>{ id[key] = hash('stale'); },pin,true);
    }
}

// Raw file hashes include an optional BOM. Source offsets and the ordered
// text digests refer to the decoded strings. A BOM-only edit still expires
// an old capture, even on a failed build with both sites unchanged.
for (const [key,index] of [['sourceSha256',0],['librarySha256',1]]) {
    const f = square(false,true);
    const bom = hash('\uFEFF'+f.texts[index]);
    f.trace[key] = bom;
    assert.throws(()=>read(f));
    f.identity[key] = bom;
    assert.equal(read(f).events[1].document,1);
    f.trace.sources[index] = bom;
    assert.throws(()=>read(f));
}
const optional = square();
optional.trace.libraryManifestSha256 = optional.identity.libraryManifestSha256 = null;
assert(read(optional).success);
reject(t=>{ t.libraryManifestSha256 = null; });
reject((t,id)=>{ id.libraryManifestSha256 = null; });
reject(t=>{ [t.manifestSha256,t.libraryManifestSha256] = [t.libraryManifestSha256,t.manifestSha256]; });
reject((t,id)=>{ id.moduleSha256 = t.moduleSha256 = hash('ambiguous'); });
reject((t,id)=>{ id.moduleSha256 = t.moduleSha256 = null; },true);
reject((t,id)=>{ id.libraryManifestSha256 = t.libraryManifestSha256 = hash('unexpected'); },true);
reject(t=>{ t.sources.reverse(); });
reject(t=>{ t.sources.pop(); });
reject((t,id,texts)=>{ texts[1] = texts[1].replace('XY','YX'); });
reject(t=>{ t.schema = 'give.linked-trace.v1'; });
reject(t=>{ t.stage = 'runtime'; });
reject(t=>{ t.truncated = true; });
reject(t=>{ t.input = '4'; });
reject(t=>{ t.activations = []; });
reject(t=>{ t.events[1].propagated = true; });

// A position can satisfy line/column arithmetic but split CRLF or 📐.
for (const invalid of [
    {document:2},{length:0},{endColumn:38},{start:89},
    {start:19,length:2,line:1,column:20,endLine:1,endColumn:22},
    {start:21,length:1,line:1,column:22,endLine:2,endColumn:1},
    {start:26,length:1,line:2,column:5,endLine:2,endColumn:6},
    {start:27,length:1,line:2,column:6,endLine:2,endColumn:7}
]) reject(t=>{
    const e = t.events[1];
    Object.assign(e.site,invalid);
    e.line = e.site.line;
    e.column = e.site.column;
});
reject(t=>{ t.events[1].initializerSite.start++; });
reject(t=>{ t.events[1].site = null; });
reject(t=>{ t.events[1].origin = 'initializer anchor'; });
reject(t=>{ t.events[1].column++; });
reject(t=>{ t.events[1].slot = 0; });
reject(t=>{ t.events[3].site.document = 1; });
reject(t=>{ t.events[3].phase = 'fault'; });
reject(t=>{ t.events[3].slot = 1; });
reject(t=>{ t.events[3].origin = 'evaluation'; });
reject(t=>{ t.success = false; });
reject(t=>{ t.success = true; },true,true);
reject(t=>{ t.diagnostic.site.document = 1; },false,true);
reject(t=>{ t.diagnostic.column++; },true,true);
reject(t=>{ t.diagnostic.site = null; },true,true);
reject(t=>{ t.events.reverse(); },true,true);
reject(t=>{ t.events[2].value = 'GV4012'; },true,true);

// Only a nonempty evaluation can end with a diagnostic marker. A capped
// prefix can carry the final diagnostic in its header even without a marker.
reject(t=>{ t.events.splice(0,2); },false,true);
reject(t=>{ t.events.push({...t.events[3]}); });
reject(t=>{ t.events[3].function = 'Wrong'; });
reject(t=>{ t.events[2].initializer = 'Wrong'; },true,true);
reject(t=>{
    t.events = [...Array(4095).fill(t.events[0]), t.events.at(-1)];
    t.truncated = true;
},true,true);

// A library can freeze its own constant before the caller uses it.
// The same lexical site then belongs to two different initializers.
const reuse = square(true);
const marker = reuse.trace.events[3];
const helper = reuse.trace.events[1].site;
const libraryFreeze = {...marker,initializer:'Increment',function:'Increment',
    site:helper,initializerSite:helper};
const lookup = {...reuse.trace.events[1],function:'Increment',operation:'Const',
    origin:'previously frozen',operands:null};
reuse.trace.events = [libraryFreeze,lookup,marker];
assert.deepEqual(read(reuse).events.map(e=>e.sites.map(s=>s.document)),[[1],[0,1],[0]]);

// A synthetic forwarding call can identify the initializer, but cannot
// place an operation at those coordinates. Discard injected navigation.
const fallback = square();
Object.assign(fallback.trace.events[1],{site:null,origin:'initializer anchor',function:'Baseline',
    operation:'call.Learn.Baseline',operands:null,document:1,sites:[fallback.trace.events[1].site]});
const anchor = read(fallback).events[1];
assert.deepEqual([anchor.document,anchor.line,anchor.column,anchor.endLine,anchor.endColumn],[-1,0,0,0,0]);
assert.deepEqual(anchor.sites,[]);
assert.equal(anchor.site,null);
assert.equal(anchor.initializerSite.document,0);

const empty = square();
empty.trace.events = [];
assert.deepEqual(read(empty).events,[]);
const missing = square(true,true);
missing.trace.events = [];
assert.deepEqual(read(missing).events,[]);
assert.equal(read(missing).diagnostic.site.document,0);
missing.trace.diagnostic.site = null;
assert.equal(read(missing).diagnostic.site,null);

// A late failure survives separately. Slot/iteration repetitions are
// compiler observations, not a scalar plan's unique slot settlements.
const late = square(false,true);
const step = {...late.trace.events[1],phase:'value',operands:'5, 5',value:'25'};
late.trace.events = Array.from({length:4096},(_,iteration)=>({...step,iteration}));
late.trace.truncated = true;
const prefix = read(late);
assert.equal(prefix.events.length,4096);
assert.equal(prefix.events.at(-1).iteration,4095);
assert.equal(prefix.success,false);
assert.equal(prefix.diagnostic.code,'GV2015');
assert.equal(prefix.diagnostic.site.document,0);
assert(!prefix.events.some(e=>e.operation==='Diagnostic'));
late.trace.success = true;
late.trace.diagnostic = null;
assert.equal(read(late).events.length,4096);
late.trace.events.push(step);
assert.throws(()=>read(late));

console.log('PASS linked build locations: source and pin, UTF-16 twins, anchors and bounded diagnostics');
