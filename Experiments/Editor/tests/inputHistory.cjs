// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// An intentionally tiny protocol fixture. The real inventory case in
// sourceInput.cjs records from the packaged compiler and execution engine.
const assert = require('node:assert/strict');
const {fixture,file} = require('./linkedFixture.cjs');
const history = require('../client/giveApplication');
const {decodeInput} = require('../client/giveOperations');
const {hash} = require('../client/linkedLocations');

async function check() {
    const {api,docs,sessions,start,begin}=fixture();
    const paths=['/one/Thing.gv','/two/Thing.gv','/three/Thing.gv'];
    const texts=['lookup(1)','convert(n)','n * n'];
    for (const [i,location] of paths.entries())
        docs.push({version:1,uri:file(location),getText:()=>texts[i]});
    const [doc,...libraries]=docs;
    const documents=texts.map(t=>({textSha256:hash(t),sourceSha256:hash(t)}));
    const names=['Desk.main','Stock.lookup','Length.convert'];
    const ops=[['call.Stock.lookup'],['call.Length.convert'],['Const','Mul','Add']];
    const bodies=ops.map((operations,i)=>({exports:[{name:names[i],plan:{result:i===2?2:1,roots:[i===2?2:1],
        steps:operations.map((name,j)=>({activity:{id:j+1,name}}))}}]}));
    const plan=Buffer.from(JSON.stringify({exports:[names[0]],bodies}));
    const methods=names.map((method,document)=>({document,method,frozen:false,sourceSha256:documents[document].sourceSha256,
        slots:document===2?[[0,0],[0,5],[0,1]]:[[0,texts[document].length]]}));
    const activations=names.map((method,i)=>({method,id:i+1,parent:i||null,slot:i?1:null,iteration:null}));
    const event=(i,slot,phase)=>({method:names[i],operation:ops[i][slot-1],slot,phase});
    const body={schema:'give.folder-recording.v1',methods,documents,plan:plan.toString('base64'),
        input:1,result:null,failure:'Overflow',truncated:false,activations,eventActivations:[3,3,3,2,1],
        events:[event(2,1,'settled'),event(2,2,'fault'),event(2,3,'skipped'),
            event(1,1,'propagated'),event(0,1,'propagated')]};
    function reply(edit=()=>{}) {
        const source=structuredClone(body);
        edit(source);
        const raw=Buffer.from(JSON.stringify(source));
        return {entry:names[0],documents,packageSha256:hash(plan),input:1,result:null,failure:'Overflow',
            recording:{payload:raw.toString('base64'),sha256:hash(raw)}};
    }
    for (const edit of [
        r=>{r.truncated=true;},r=>{r.events.pop();r.eventActivations.pop();},
        r=>{r.events.splice(1,1);r.eventActivations.splice(1,1);},
        r=>{r.events[2].phase='bad';},r=>{r.events[1].operation='Sub';},r=>{r.events[4].phase='settled';},
        r=>{r.eventActivations[0]=1;},r=>{r.activations[2].parent=1;},
        r=>{r.methods[2].document=3;},r=>{r.methods[2].document=0;},r=>{r.methods[0].slots[0][1]=200;},
        r=>{r.documents.reverse();},r=>{r.input=2;},r=>{r.failure='Contract';},
        r=>{r.plan='AA==';},r=>{r.events.length=4097;}
    ]) assert.equal(decodeInput(reply(edit),texts),null,String(edit));
    const damaged=reply();
    damaged.recording.sha256='f'.repeat(64);
    assert.equal(decodeInput(damaged,texts),null);
    function selection() {
        let active=true,retire;
        return {libraries,attach:fn=>{retire=fn;},check:async()=>assert(active),current:()=>active,
            paths:()=>paths.map(path=>({name:'Thing.gv',path})),dispose(){active=false;retire?.();}};
    }
    const selected=selection();
    assert(history.completeInput(doc,selected,reply()));
    const trace=await history.inputSnapshot(doc);
    assert.deepEqual([trace.events.length,trace.unmapped,trace.skipped],[3,1,1]);
    assert.deepEqual(trace.events.map(e=>e.phase),['fault','propagated','propagated']);
    const launch=async()=>{
        const record=await history.inputSnapshot(doc);
        assert(await start(doc,record,history.session(record)));
        const session=sessions.at(-1);
        await begin(session);
        return session;
    };
    const a=await launch(), b=await launch();
    const stack=await a.send('stackTrace');
    assert.deepEqual(stack.stackFrames.map(f=>f.source.path),paths.slice().reverse());
    assert.equal(stack.totalFrames,3);
    assert.deepEqual((await a.send('stackTrace',{startFrame:1,levels:1})).stackFrames,[stack.stackFrames[1]]);
    assert.equal((await a.vars())['Final failure'],'Overflow');
    assert.equal((await a.vars()).Value,undefined);
    assert.equal((await a.send('setBreakpoints',{source:{path:paths[1]},breakpoints:[{line:1}]}))
        .breakpoints[0].verified,false);
    await a.send('next');
    assert.equal((await a.vars()).Phase,'propagated');
    assert.equal((await b.vars()).Phase,'fault');
    await a.send('stepBack');
    assert.equal((await a.vars()).Phase,'fault');
    selected.dispose();
    assert.equal(a.ended(),1);
    assert.equal(b.ended(),1);
    await assert.rejects(history.inputSnapshot(doc),/No complete/);
    const gap=selection();
    assert(history.completeInput(doc,gap,reply(r=>{
        r.methods[1].document=-1;r.methods[1].slots=[];r.methods[1].sourceSha256=null;
    })));
    const c=await launch();
    assert.equal((await c.send('stackTrace')).totalFrames,1);
    history.forget(doc);
    assert.equal(c.ended(),1);
    const generated=selection();
    assert(history.completeInput(doc,generated,reply(r=>{r.methods[2].slots[1]=[0,0];})));
    const d=await launch();
    assert.equal((await d.vars()).Source,'Unmapped runtime operation');
    assert.equal((await d.vars()).Settlement,'2/5');
    assert.equal((await d.stack()).source,undefined);
    assert.equal((await d.send('setBreakpoints',{source:{path:paths[2]},breakpoints:[{line:1}]}))
        .breakpoints[0].verified,false);
    assert.deepEqual((await history.inputSnapshot(doc)).events[0].sites,[]);
    history.forget(doc);
    assert.equal(d.ended(),1);
    assert.equal(history.completeInput(doc,selection(),damaged),false);
    await assert.rejects(history.inputSnapshot(doc),/No complete/);
    assert.equal(api.workspace.isTrusted,true);
    console.log('PASS input recording integrity, exact frames, omitted sites, skipped operations, independent cursors and withdrawal');
}

module.exports=check;
if (require.main===module) check().catch(error=>{console.error(error);process.exitCode=1;});
