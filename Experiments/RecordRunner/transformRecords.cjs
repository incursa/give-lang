// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Build Library and RecordRunner in Release, then run this file with Node.
// As in the editor, descriptor 3 carries only the two private observation frames.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {spawnSync} = require('node:child_process');
const {decode} = require('../Editor/client/giveOperations');
const dll = (project,name)=>path.resolve(__dirname,'..',project,'bin/Release/net10.0',name+'.dll');
const library = dll('Library','Monad.Library');
const runner = dll('RecordRunner','RecordRunner');
const dir = fs.mkdtempSync(path.join(os.tmpdir(),'give-record-transform-'));
const file = path.join(dir,'App.gv');
const manifest = JSON.stringify({schema:'give.project.v3',source:'App.gv'});
const plan = path.join(dir,'plan.json');
const v1 = 'give.transform.v1', v2 = 'give.transform.v2';
const chain = Array.from({length:150},(_,i)=>'var v'+i+' = '+(i?'v'+(i-1):'n')+' + 1;').join('\n');

function invoke(args,input='',status=0) {
    const r = spawnSync('dotnet',args,{input,encoding:'utf8',maxBuffer:16<<20,
        stdio:['pipe','pipe','pipe','pipe']});
    assert.ifError(r.error);
    assert.equal(r.status,status,r.stderr);
    if (status) { assert.equal(r.stdout,''); assert(r.stderr); }
    else assert.equal(r.stderr,'');
    return r;
}

function compile(body,version=v2) {
    const source = 'namespace Audit;\nprivate int Grow(int n){\n'+chain+'\nreturn v149;\n}\n'+body+'\n';
    fs.writeFileSync(file,source);
    const plain = invoke([library,'project-plan',file]);
    const observed = invoke([library,'project-observed',file]);
    assert.equal(plain.stdout,observed.stdout);
    const model = JSON.parse(plain.stdout);
    assert.equal(model.schema,version);
    fs.writeFileSync(plan,plain.stdout);
    const doc = {getText:()=>source,positionAt(offset) {
        const prefix = source.slice(0,offset).split('\n');
        return {line:prefix.length-1,character:prefix.at(-1).length};
    }};
    return {doc,sites:observed.output[3],model};
}

function outcome(input,failure) {
    const r = invoke([runner,'--transform-outcome',plan,'-'],input);
    assert.deepEqual(JSON.parse(r.stdout),{failure});
    assert.equal(r.output[3],'');
}

function observe({sites,doc},input,status) {
    const plain = invoke([runner,plan,'-'],input,status);
    const observed = invoke([runner,'--observe',plan,'-'],input,status);
    assert.equal(plain.stdout,observed.stdout);
    assert.equal(plain.stderr,observed.stderr);
    assert.equal(plain.output[3],'');
    const wire = sites + observed.output[3];
    assert(!wire.includes('private-note'));
    const log = decode(wire,doc,manifest);
    assert(log && !log.truncated);
    assert.equal(log.success,status===0);
    assert.equal(decode(wire,doc,manifest+' '),null);
    assert.equal(decode(wire,{...doc,getText:()=>doc.getText()+' '},manifest),null);
    const adds = log.events.filter(e=>e.operation==='Add');
    assert.deepEqual(adds.map(e=>e.line),Array.from({length:150},(_,i)=>3+i));
    assert(adds.some(e=>e.function.includes('.Continuation.')));
    if (status) assert.equal(log.events.filter(e=>e.phase==='fault' && e.operation==='Div').length,1);
    return plain.stdout;
}

try {
    fs.writeFileSync(file+'.json',manifest);
    const old = compile('public int main(int n){return Grow(n);}',v1);
    assert.equal(JSON.parse(observe(old,'4',0)),'154');
    outcome('4',null);
    fs.writeFileSync(plan,JSON.stringify({...old.model,schema:v2}));
    invoke([runner,plan,'-'],'4',1);

    const records = `private bool Positive(int start,int divisor){return start>0;}
public record Counts { int start; int divisor; requires Positive; }
public record Order { Counts info; bool active; bytes data; lines tags; text note; }
public record Reply { int amount; Counts before; bool active; bytes data; lines tags; text note; }`;
    const app = compile(records+`
public Reply main(Order o) {
    return Reply(Grow(o.info.start)/o.info.divisor,o.info,o.active,o.data,o.tags,o.note);
}`);
    // Supply every object in a different order from its declared leaf ports.
    const fields = {note:'private-note 🪁',tags:['','two'],data:'AP8=',active:false};
    const info = divisor=>({type:'Counts',fields:{divisor,start:'4'}});
    const order = divisor=>JSON.stringify({type:'Order',fields:{...fields,info:info(divisor)}});
    const value = {type:'Reply',fields:{amount:'77',before:info('2'),...fields}};
    assert.deepEqual(JSON.parse(observe(app,order('2'),0)),value);
    outcome(order('2'),null);
    observe(app,order('0'),1);
    outcome(order('0'),'DivisionByZero');
    // A well-framed record still runs its nested contract before the main divide.
    const rejected = order('0').replace('"start":"4"','"start":"0"');
    outcome(rejected,'Contract');
    const invalid = invoke([runner,'--observe',plan,'-'],rejected,1);
    const log = decode(app.sites+invalid.output[3],app.doc,manifest);
    assert(log && !log.success && log.events.some(e=>e.phase==='fault' && e.operation==='Require'));
    assert(!log.events.some(e=>e.operation==='Add' || e.operation==='Div'));

    // Bad transport must never be reported as a program fault or start recording.
    for (const bad of [order(2),order('0').replace('Counts','Other'),
        order('2').replace('"start":','"start":"3","start":'),order('2').replace('AP8=','!')]) {
        for (const flag of ['--observe','--transform-outcome'])
            assert.equal(invoke([runner,flag,plan,'-'],bad,1).output[3],'');
    }
    invoke([runner,'--stream',plan,'-'],order('2'),1);
    for (const model of [app.model.package,{...app.model,schema:v1},{...app.model,schema:'give.transform.v3'}]) {
        fs.writeFileSync(plan,JSON.stringify(model));
        invoke([runner,plan,'-'],order('2'),1);
    }

    compile(records+'\npublic int main(Counts c){return Grow(c.start)/c.divisor;}');
    const input = path.join(dir,'input.json');
    fs.writeFileSync(input,JSON.stringify(info('2')));
    assert.equal(JSON.parse(invoke([runner,plan,input]).stdout),'77');
    compile(records+'\npublic Counts main(int n){return Counts(n,Grow(n));}');
    assert.deepEqual(JSON.parse(invoke([runner,plan,'-'],'4').stdout),info('154'));
    compile(records+'\npublic Counts main(){return Counts(4,Grow(4));}');
    assert.deepEqual(JSON.parse(invoke([runner,plan,path.join(dir,'absent')]).stdout),info('154'));
    console.log('PASS retained v1/v2 transport, outcomes, split-source replay and rejected inputs');
} finally {
    fs.rmSync(dir,{recursive:true,force:true});
}
