// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// After Release builds of Library and RecordRunner. No external editor.
const assert = require('node:assert/strict');
const child = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

function run(project, name, args, input='') {
    const dll = path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll');
    const result=child.spawnSync('dotnet',[dll,...args],{input,encoding:'utf8',maxBuffer:4<<20});
    assert.ifError(result.error);
    assert.equal(result.status,0,result.stderr);
    return JSON.parse(result.stdout);
}
function compile(dir,name,source) {
    const file=path.join(dir,name+'.gv'), bundle=file+'.trace';
    fs.writeFileSync(file,source);
    fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:path.basename(file)}));
    fs.writeFileSync(bundle,JSON.stringify(run('Library','Monad.Library',['project-trace',file])));
    const lines=source.split('\n');
    const doc={version:1,uri:{fsPath:file},getText:()=>source,lineCount:lines.length,lineAt:i=>({text:lines[i]})};
    return (n,mode='--trace-activations')=>({doc,
        trace:run('RecordRunner','RecordRunner',[mode,bundle,'-'],String(n))});
}

async function test(dir) {
    const loops=compile(dir,'Nested',`namespace Nested;
public int main(int seed) {
    var sum=0;
    var spare=0;
    for(var i=0;i<2;i++){
        for(var j=0;j<2;j++){
            sum=sum+10/(seed-i);
            spare=spare+100/0;
        }
    }
    return sum;
}`);
    const folds=compile(dir,'Repeated',`namespace Repeated;
private int Step(int n,int i){return 10/n;}
public int main(int n){return Fold(n,2,Step)+Fold(2,2,Step);}`);
    const ok=loops(2), failed=loops(1), old=loops(2,'--trace');
    const repeated=folds(2), capped=folds(4096), partial=folds(1500);
    const simple=compile(dir,'Simple',`namespace Simple;
public int main(int n){var sum=0;for(var i=0;i<n;i++){sum=sum+i;}return sum;}`)(3);
    assert.equal(simple.trace.activations.length,4);
    assert.equal(simple.trace.events.at(-1).value,'3');
    assert(partial.trace.truncated && !partial.trace.activationTruncated);
    const {activations,eventActivations,activationTruncated,...legacy}=ok.trace;
    assert.deepEqual(legacy,old.trace);
    assert.deepEqual(ok.trace,loops(2).trace);
    assert.equal(activationTruncated,false);
    assert.equal(legacy.failure,null);
    assert.equal(legacy.events.at(-1).value,'30');
    assert.equal(failed.trace.failure,'DivisionByZero');
    assert.deepEqual(activations.map(a=>a.parent),[null,1,1,3,3,2,2]);
    // Lazy fields demand the second outer visit's inner loop first, but
    // materialize the first visit's arithmetic before the second's.
    function divisions(t) {
        return t.events.flatMap((e,i)=>e.operation==='Div' ? [t.eventActivations[i]] : []);
    }
    assert.deepEqual(divisions(ok.trace),[6,7,4,5]);
    assert.deepEqual(divisions(failed.trace),[6,7,4]);
    assert.deepEqual(divisions(repeated.trace),[2,3,4,5]);
    assert.notEqual(repeated.trace.activations[1].slot,repeated.trace.activations[3].slot);
    assert(capped.trace.truncated && capped.trace.activationTruncated);
    assert.equal(capped.trace.activations.length,4096);
    assert.equal(capped.trace.eventActivations.length,4096);

    for (const key of Object.keys(launchers))
        child[key]=()=>assert.fail('Process launched on replay: '+key);
    let factory,adapter,seq=0;
    const messages=[], listen=()=>({dispose(){}});
    const api={
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class { event=fn=>{this.fire=fn;}; dispose(){} },
        DebugAdapterInlineImplementation:class { constructor(a){adapter=a;} },
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},startDebugging(_,configuration){
            factory.createDebugAdapterDescriptor({configuration});
            adapter.onDidSendMessage(m=>messages.push(m));
            return true;
        }}
    };
    const replay=require('../client/giveReplay').register(api,{subscriptions:[]});
    function send(command,args={}) {
        messages.length=0;
        adapter.handleMessage({type:'request',seq:++seq,command,arguments:args});
        assert.equal(messages[0].success,true,messages[0].message);
        return messages[0].body;
    }
    for (const {doc,trace} of [ok,failed,repeated,simple,capped,partial,old]) {
        const copy=structuredClone(trace);
        assert(await replay(doc,copy));
        if (copy.activations) { copy.activations[1].parent=123; copy.eventActivations.fill(999); }
        send('initialize'); send('launch'); send('configurationDone');
        function inspect(i) {
            const e=trace.events[i], id=trace.eventActivations?.[i], owner=trace.activations?.[id-1];
            const frame=send('stackTrace').stackFrames[0];
            const values=send('variables',{variablesReference:1}).variables;
            const v=Object.fromEntries(values.map(item=>[item.name,item.value]));
            assert.deepEqual([frame.line,frame.column],[e.line,e.column]);
            assert.equal(v.Activation,id?.toString());
            assert.equal(v['Caller activation'],owner?.parent?.toString());
            assert.equal(v['Caller slot'],owner?.slot?.toString());
            if (owner?.parent) {
                const parent=trace.activations[owner.parent-1];
                assert.equal(v.Caller,parent.method+(parent.iteration===null?'':'['+parent.iteration+']'));
            }
            if (trace.activationTruncated) assert.match(v['Activation limit'],/prefix/);
            return {frame,values};
        }
        const frames=[inspect(0)];
        for (let i=1;i<Math.min(128,trace.events.length);i++) {
            send('next');
            if (trace.eventActivations) assert(messages.at(-1).body.description.includes('activation '+trace.eventActivations[i]));
            frames.push(inspect(i));
        }
        for (let i=frames.length-2;i>=0;i--) {
            send('stepBack');
            assert.deepEqual(inspect(i),frames[i]);
        }
        adapter.dispose();
    }
    for (const tamper of [
        t=>delete t.activationTruncated, t=>t.activationTruncated=true,
        t=>t.activations[0].parent=1, t=>t.activations[1].parent=2,
        t=>t.activations[1].slot=0, t=>t.activations[1].slot=4,
        t=>t.activations[2].iteration=0, t=>t.activations[1].method='Other',
        t=>t.eventActivations.pop(), t=>t.eventActivations[0]=0,
        t=>t.eventActivations[0]=2, t=>t.eventActivations[0]=1.5,
        t=>t.eventActivations[0]=8, t=>t.activations.length=4097
    ]) {
        const bad=structuredClone(ok.trace);
        tamper(bad);
        await assert.rejects(replay(ok.doc,bad),/activation metadata/);
    }
    console.log('PASS scalar activation identity, lazy ownership, faults, cap, legacy, metadata rejection and reverse replay');
}

const dir=fs.mkdtempSync(path.join(os.tmpdir(),'give-activations-'));
const launchers=Object.fromEntries(['exec','execSync','execFile','execFileSync','spawn','spawnSync','fork'].map(k=>[k,child[k]]));
test(dir).finally(()=>{
    Object.assign(child,launchers);
    fs.rmSync(dir,{recursive:true,force:true});
}).catch(error=>{console.error(error);process.exitCode=1;});
