// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// POSIX, after Release builds of Library and RecordRunner.
const assert = require('node:assert/strict');
const child = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {PassThrough} = require('node:stream');

const source=`namespace Demo;
import Give.Console;
public int main(int seed){
    var sum=0;
    var unused=0;
    for(var i=0;i<2;i++){
        for(var j=0;j<2;j++){
            sum=sum+10/(seed-i);
            unused=unused+100/0;
        }
    }
    Console.WriteLine(sum);
    return 0;
}
`;
const marker='give.editor.retained.v2\n';

function exec(project,name,args,input='',status=0) {
    const dll=path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll');
    const r=child.spawnSync('dotnet',[dll,...args],{input,encoding:'utf8',stdio:['pipe','pipe','pipe','pipe']});
    assert.ifError(r.error);
    assert.equal(r.status,status,r.stderr);
    return r;
}
function compile(dir,name,text) {
    const file=path.join(dir,name+'.gv'), plan=file+'.plan';
    const manifest=JSON.stringify({schema:'give.project.v3',source:path.basename(file)});
    fs.writeFileSync(file,text);
    fs.writeFileSync(file+'.json',manifest);
    const build=exec('Library','Monad.Library',['project-observed',file]);
    fs.writeFileSync(plan,build.stdout);
    const lines=text.split('\n');
    const doc={version:1,uri:{fsPath:file},getText:()=>text,lineCount:lines.length,
        lineAt:i=>({text:lines[i]}),positionAt:n=>{
            const a=text.slice(0,n).split('\n');
            return {line:a.length-1,character:a.at(-1).length};
        }};
    return (input,expected,legacy=false)=>{
        const result=exec('RecordRunner','RecordRunner',[legacy?'--observe':'--observe-activations',plan,'-'],
            input,expected?0:1);
        assert.equal(result.stdout,expected);
        const map=build.output[3], run=JSON.parse(result.output[3]);
        const wire=map+(legacy?'':marker)+result.output[3];
        return {doc,manifest,run,map,wire,input,expected};
    };
}

// Synthetic adapter stress only. Four visits to a chain of 1,023 helpers
// fill 4,093 of 4,096 admissions. No compiler or runtime depth claim.
function deepTape(row) {
    const depth=1024;
    const map=JSON.parse(row.map);
    map.methods=Array.from({length:depth},(_,i)=>({
        method:i?'Demo.M'+i:'Demo.main',slots:[[0,1]]
    }));
    const activations=[],eventActivations=[],events=[];
    function admit(level,parent,iteration=null) {
        const id=activations.length+1, method=map.methods[level].method;
        activations.push({id,method,parent,slot:parent?1:null,iteration});
        return id;
    }
    function settle(id,operation) {
        eventActivations.push(id);
        events.push({method:activations[id-1].method,slot:1,operation,phase:'settled'});
    }
    admit(0,null);
    for (let i=0;i<4;i++) {
        let id=admit(1,1,i);
        for (let j=2;j<depth;j++) id=admit(j,id);
        settle(id--,'Const');
        for (let j=depth-1;j>1;j--) settle(id--,'call.Demo.M'+j);
    }
    settle(1,'Iterate.Demo.M1');
    const run={...row.run,events,activations,eventActivations};
    return {...row,wire:JSON.stringify(map)+'\n'+marker+JSON.stringify(run)+'\n'};
}

async function test(dir) {
    const nested=compile(dir,'Deep',`namespace Nested;
import Give.Console;
private int Inner(int x){
    var sum=0;
    for(var j=0;j<2;j++){
        sum=sum+10/x;
    }
    return sum;
}
private int Outer(int seed){
    var sum=0;
    for(var i=0;i<2;i++){
        sum=sum+Inner(seed-i);
    }
    return sum;
}
public int main(int seed){
    Console.WriteLine(Outer(seed));
    return 0;
}
`);
    const nestedOk=nested('2','30\n'), nestedFault=nested('1','');
    const capture=compile(dir,'Nested',source);
    const ok=capture('2','30\n'), fail=capture('1',''), old=capture('2','30\n',true);
    const alias=compile(dir,'Alias',`namespace T;
import Give.Console;
private int Alias(int n){return n;}
private int Plus(int n){return n+1;}
private int Step(int n,int i){return n+1;}
public int main(int seed){
    var sum=Fold(2,Plus(Alias(seed)),Step);
    for(var i=0;i<3;i++){sum=sum+1;}
    Console.WriteLine(sum);
    return 0;
}`)('2','8\n');
    const many=compile(dir,'Many',source.replace('i<2','i<512'))('512','54\n');
    const {schema,activations,eventActivations,...same}=ok.run;
    assert.equal(schema,'give.editor.run.v2');
    assert.deepEqual({...same,schema:'give.editor.run.v1'},old.run);
    assert.deepEqual(activations.map(a=>a.parent),[null,1,1,3,3,2,2]);
    assert.deepEqual(ok.run.events.flatMap((e,i)=>e.operation==='Div'?[eventActivations[i]]:[]),[6,7,4,5]);
    assert(many.run.truncated);
    assert.equal(many.run.activations,null);
    assert.equal(many.run.eventActivations,null);

    // Use only the original process pipes from here on.
    for (const key of Object.keys(launchers)) child[key]=()=>assert.fail('Relaunched on replay: '+key);
    const {decode}=require('../client/giveOperations');
    const history=require('../client/giveApplication');
    const parse=wire=>decode(wire,ok.doc,ok.manifest,true);
    assert.equal(decode(ok.wire,ok.doc,ok.manifest),null);
    assert.equal(parse(ok.wire.replace(marker,'')),null);
    assert.equal(parse(old.wire.replace(old.map,old.map+marker)),null);
    assert.equal(parse(ok.wire+marker),null);
    assert.equal(parse(marker),undefined);
    assert.equal(parse(ok.wire.replace('Demo.main','Demo.fail')),null);
    for (const edit of [
        t=>t.plan='0'.repeat(64),t=>t.activations[2].parent=3,t=>t.activations[3].slot=1,
        t=>t.activations[3].iteration=1,t=>t.activations[1].id=3,t=>t.eventActivations.pop(),
        t=>t.eventActivations[2]=0,t=>t.eventActivations[0]=2,t=>t.truncated=true
    ]) {
        const copy=structuredClone(ok.run);
        edit(copy);
        assert.equal(parse(ok.map+marker+JSON.stringify(copy)+'\n'),null);
    }
    const sent=[], listen=()=>({dispose(){}});
    let seq=0, factory,adapter,doc;
    const api={
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class {event=f=>{this.fire=f;};dispose(){}},SymbolKind:{Function:11},
        commands:{executeCommand:async()=>[{kind:11,name:'main',
            selectionRange:{start:doc.positionAt(doc.getText().indexOf('main('))}}]},
        DebugAdapterInlineImplementation:class {constructor(a){adapter=a;}},
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},startDebugging(_,configuration){
            factory.createDebugAdapterDescriptor({configuration});
            adapter.onDidSendMessage(m=>sent.push(m));
            return true;
        }}
    };
    const replay=require('../client/giveReplay').register(api,{subscriptions:[]});
    function send(command,args={}) {
        sent.length=0;
        adapter.handleMessage({type:'request',seq:++seq,command,arguments:args});
        assert.equal(sent[0].success,true,sent[0].message);
        return sent[0].body;
    }
    async function open(row) {
        doc=row.doc;
        const log=history.capture(), stream=new PassThrough();
        log.attach(stream,true);stream.end(row.wire);log.input(row.input.length);
        if (row.expected) log.output(row.expected.length);
        log.complete(doc,row.manifest,{consoleApp:true},row.expected?0:1,row.expected,!row.expected);
        const trace=await history.snapshot(api,doc,row.manifest);
        assert(await replay(doc,trace));
        send('initialize');send('launch');send('configurationDone');
        return trace;
    }
    function inspect() {
        const stack=send('stackTrace');
        const fields=send('variables',{variablesReference:1}).variables;
        return {frames:stack.stackFrames,...Object.fromEntries(fields.map(v=>[v.name,v.value]))};
    }
    for (const row of [ok,fail,old]) {
        const trace=await open(row);
        const frames=[inspect()];
        for (let i=1;i<trace.events.length;i++) {
            send('next');
            frames.push(inspect());
        }
        const hits=frames.filter(f=>f.Operation.endsWith(' Div'));
        assert.deepEqual(hits.map(f=>f.Phase),row===fail?['settled','settled','fault','fault']:Array(4).fill('settled'));
        assert.equal(frames.filter(f=>f.Operation.endsWith('WriteLine') && f.Phase==='settled').length,row===fail?0:1);
        assert.equal(frames.at(-1).Activation,undefined);
        if (row===old) assert(hits.every(f=>f.frames.length===1 && !f.Activation));
        else {
            assert.deepEqual(hits.map(f=>f['Caller activation']),['2','2','3','3']);
            assert.deepEqual(hits.map(f=>f.Caller),['Demo.Loop0[0]','Demo.Loop0[0]','Demo.Loop0[1]','Demo.Loop0[1]']);
            assert(hits.every(f=>f.frames[0].line===8 && f.frames[1].line===7));
        }
        for (let i=frames.length-2;i>=0;i--) {
            send('stepBack');
            assert.deepEqual(inspect(),frames[i]);
            if (frames[i].frames.length===2) {
                assert.deepEqual(send('stackTrace',{startFrame:1,levels:1}).stackFrames,[frames[i].frames[1]]);
                assert.deepEqual(send('scopes',{frameId:2}).scopes,[]);
            }
        }
        adapter.dispose();
    }
    const unmapped=JSON.parse(ok.map);
    unmapped.methods.find(m=>m.method==='Demo.Loop0').slots[activations[3].slot-1]=[0,0];
    const noSite=await open({...ok,wire:ok.wire.replace(ok.map,JSON.stringify(unmapped)+'\n')});
    assert(noSite.unmapped>0);
    send('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[{line:8,column:21}]});
    send('continue');
    assert.equal(inspect()['Caller activation'],'2');
    assert.equal(inspect().frames.length,1);
    adapter.dispose();
    const reused=await open(alias);
    assert(!reused.truncated);
    assert(!reused.events.some(e=>e.function==='T.Alias')); // Forwarded argument, no owned settlement.
    assert(reused.events.some(e=>e.operation==='call.T.Alias'));
    const adds=reused.events.filter(e=>e.operation==='Add');
    assert.equal(new Set(adds.map(e=>e.owner.id)).size,6);
    assert.deepEqual(adds.map(e=>e.owner.iteration),[null,0,1,0,1,2]);
    adapter.dispose();
    // The inner scalar loop is eligible for frame reuse. Both its visits
    // have distinct identities beneath each outer call to Inner.
    for (const row of [nestedOk,nestedFault]) {
        const trace=await open(row);
        const snapshots=[];
        for (let i=0;i<trace.events.length;i++) {
            if (i) send('next');
            snapshots.push(inspect());
        }
        const divisions=snapshots.filter(f=>f.Operation.endsWith(' Div'));
        const ids=row===nestedOk?[5,6,9,10]:[5,6,9];
        assert.deepEqual(divisions.map(f=>Number(f.Activation)),ids);
        assert.equal(divisions.at(-1).Phase,row===nestedOk?'settled':'fault');
        for (const hit of divisions) {
            assert.deepEqual(hit.frames.map(f=>[f.line,f.column,f.endLine,f.endColumn]),
                [[6,17,6,21],[5,5,7,6],[13,17,13,30],[12,5,14,6],[18,23,18,34]]);
            assert.deepEqual(hit.frames.slice(1).map(f=>Number(/^Admitted by activation (\d+)/.exec(f.name)[1])),
                Number(hit.Activation)<7?[4,3,2,1]:[8,7,2,1]);
        }
        for (let i=snapshots.length-2;i>=0;i--) {
            send('stepBack');
            assert.deepEqual(inspect(),snapshots[i]);
            if (snapshots[i].frames.length===5) {
                assert.deepEqual(send('stackTrace',{startFrame:2,levels:2}),
                    {totalFrames:5,stackFrames:snapshots[i].frames.slice(2,4)});
                assert.deepEqual(send('scopes',{frameId:5}).scopes,[]);
            }
        }
        adapter.dispose();
    }
    // Drop the middle call site only. The mapped root beyond that gap
    // cannot be reached by skipping a missing link.
    const hole=JSON.parse(nestedOk.map);
    const inner=nestedOk.run.activations.find(a=>a.method==='Nested.Inner');
    hole.methods.find(m=>m.method==='Nested.Loop1').slots[inner.slot-1]=[0,0];
    const missing=await open({...nestedOk,wire:nestedOk.wire.replace(nestedOk.map,JSON.stringify(hole)+'\n')});
    for (const e of missing.events.slice(1)) {
        send('next');
        if (e.operation==='Div') assert.deepEqual(inspect().frames.map(f=>f.line),[6,5]);
    }
    adapter.dispose();

    const stress=await open(deepTape(ok));
    assert.equal(stress.events.filter(e=>e.owner).length,4093);
    send('next'); // stdin, stdout, then first recorded leaf
    send('next');
    const src=adapter.sources[0];
    let built=0, lookups=0;
    adapter.callers=new Proxy(adapter.callers,{get(target,key){lookups++;return target[key];}});
    Object.defineProperty(adapter.sources,0,{get(){built++;return src;}});
    const tail=send('stackTrace',{startFrame:1022,levels:2});
    assert.equal(tail.totalFrames,1024);
    assert.deepEqual(tail.stackFrames.map(f=>f.id),[1023,1024]);
    assert.match(tail.stackFrames[1].name,/^Admitted by activation 1 /);
    assert.equal(built,2,'a page must not render undisplayed frames');
    assert(lookups<=15,'seek must skip ancestors outside the requested page');
    assert.deepEqual(send('stackTrace',{startFrame:1024}),{totalFrames:1024,stackFrames:[]});
    assert.equal(built,2);
    const all=send('stackTrace',{levels:0}).stackFrames;
    assert.equal(all.length,1024);
    assert.equal(built,2+1024);
    for (const start of [0,1,2,3,64,255,256,511,512,990,1023])
        assert.deepEqual(send('stackTrace',{startFrame:start,levels:3}).stackFrames,all.slice(start,start+3));
    doc.version++;
    sent.length=0;
    adapter.handleMessage({type:'request',seq:++seq,command:'stackTrace',arguments:{}});
    assert.equal(sent[0].success,false);
    assert.equal(sent.at(-1).event,'terminated');
    assert.equal(adapter.callers,null);
    adapter.dispose();
    const capped=await open(many);
    assert(capped.truncated && capped.events.every(e=>!e.owner));
    send('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[{line:8,column:21}]});
    send('continue');
    assert.equal(inspect().frames.length,1);
    adapter.dispose();
    await assert.rejects(open({...ok,wire:marker}),/mismatched/);
    await assert.rejects(open({...ok,wire:ok.wire.replace(marker,'')}),/mismatched/);
    await assert.rejects(history.snapshot(api,ok.doc,ok.manifest),/mismatched/);
    console.log('PASS retained admission order, paged caller chains, original Console run, lazy faults, caller navigation, cap and mixed-tool refusals');
}

const dir=fs.mkdtempSync(path.join(os.tmpdir(),'give-retained-'));
const launchers=Object.fromEntries(['spawn','spawnSync','exec','execFile','execSync','execFileSync','fork'].map(k=>[k,child[k]]));
test(dir).finally(()=>{
    Object.assign(child,launchers);
    fs.rmSync(dir,{recursive:true,force:true});
}).catch(error=>{console.error(error);process.exitCode=1;});
