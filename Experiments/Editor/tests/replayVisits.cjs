// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// POSIX, after Release builds of Library and RecordRunner. Two Fold calls
// restart Step's iteration at zero and reuse the same lowered slots.
const assert = require('node:assert/strict');
const child = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {PassThrough} = require('node:stream');

function invoke(project,name,args,input='') {
    const dll = path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll');
    const r = child.spawnSync('dotnet',[dll,...args],{input,encoding:'utf8',stdio:['pipe','pipe','pipe','pipe']});
    assert.ifError(r.error);
    assert.equal(r.status,0,r.stderr);
    return r;
}

function capture(dir,name,count,consoleApp=false) {
    const text = `namespace Visits;
${consoleApp?'import Give.Console;':''}
private int Step(int n,int i) {
    return 10 / n;
}
public int main(int seed) {
    var first = Fold(${count}, 2, Step);
    var next = Fold(2, seed, Step);
    ${consoleApp?'Console.WriteLine(first + next); return 0;':'return first + next;'}
}
`;
    const file=path.join(dir,name+'.gv'), plan=path.join(dir,name+'.json');
    const manifest=JSON.stringify({schema:'give.project.v3',source:path.basename(file)});
    fs.writeFileSync(file,text);
    fs.writeFileSync(file+'.json',manifest);
    const lines=text.split('\n');
    const doc={uri:{fsPath:file},version:1,lineCount:lines.length,getText:()=>text,
        lineAt:i=>({text:lines[i]}),positionAt(offset) {
            const parts=text.slice(0,offset).split('\n');
            return {line:parts.length-1,character:parts.at(-1).length};
        }};
    const built=invoke('Library','Monad.Library',[consoleApp?'project-observed':'project-trace',file]);
    fs.writeFileSync(plan,built.stdout);
    const run=seed=>invoke('RecordRunner','RecordRunner',[consoleApp?'--observe':'--trace',plan,'-'],seed);
    if (!consoleApp) return {doc,trace:seed=>JSON.parse(run(seed).stdout)};
    const result=run('2');
    assert.equal(result.stdout,'4\n');
    const log=require('../client/giveApplication').capture(), channel=new PassThrough();
    log.attach(channel);
    channel.end(built.output[3]+result.output[3]);
    log.input(1);
    log.output(Buffer.byteLength(result.stdout));
    log.complete(doc,manifest,{consoleApp:true},0,'');
    return {doc,manifest};
}

async function test(dir) {
    const {doc,trace}=capture(dir,'Count',2);
    const ok=trace('2'), failure=trace('0');
    const many=capture(dir,'Many',70), long=many.trace('2');
    const app=capture(dir,'Once',2,true);
    const divs=ok.events.filter(e=>e.operation==='Div');
    assert.deepEqual(divs.map(e=>e.iteration),[0,1,0,1]);
    assert.deepEqual(divs[0],divs[2]);
    assert.equal(failure.failure,'DivisionByZero');
    for (const key of Object.keys(launchers))
        child[key]=()=>assert.fail('Unexpected child during replay: '+key);

    let factory, adapter, seq=0;
    const sent=[];
    const listen=()=>({dispose(){}});
    const api={
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class { event=fn=>{this.fire=fn;}; dispose(){} },
        SymbolKind:{Function:11},commands:{executeCommand:async()=>[{kind:11,name:'main',
            selectionRange:{start:app.doc.positionAt(app.doc.getText().indexOf('main('))}}]},
        DebugAdapterInlineImplementation:class { constructor(a){adapter=a;} },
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
    async function open(source,recording) {
        assert(await replay(source,recording));
        send('initialize'); send('launch'); send('configurationDone');
        const bp=send('setBreakpoints',{source:{path:source.uri.fsPath},breakpoints:[{line:4,column:12}]});
        assert(bp.breakpoints[0].verified);
    }
    const rows=variablesReference=>send('variables',{variablesReference}).variables;
    function division(direction='continue') {
        // Const and Div share row and column. Count each independently.
        for (let i=0;i<2;i++) {
            send(direction);
            const stop=sent.at(-1).body;
            const frame=send('stackTrace').stackFrames[0];
            if (frame.name.endsWith(' Const')) continue;
            assert.match(frame.name,/ Div$/);
            assert.deepEqual([frame.line,frame.column],[4,12]);
            const vars=Object.fromEntries(rows(1).map(v=>[v.name,v.value]));
            const visit=Number(vars['Recorded visit']);
            assert(frame.name.startsWith('Visit '+visit+' · '));
            assert(stop.description.includes('visit '+visit));
            const scope=send('scopes',{frameId:1}).scopes.find(s=>s.name.startsWith('Earlier visits'));
            assert.equal(!!scope,visit>1);
            return {frame,vars,stop,visit,earlier:scope?rows(scope.variablesReference):[],ref:scope?.variablesReference};
        }
        assert.fail('Expected a recorded division');
    }

    await open(doc,ok);
    const first=division(), second=division(), third=division();
    assert.deepEqual([first.visit,second.visit,third.visit],[1,2,3]);
    assert.notEqual(first.frame.name,third.frame.name);
    assert.deepEqual(third.earlier.map(r=>r.value),['2','5']);
    assert.deepEqual(division('reverseContinue'),second);
    assert.deepEqual(rows(third.ref),[]);
    assert.deepEqual(division('reverseContinue'),first);
    assert.deepEqual(rows(third.ref),[]);
    assert.deepEqual(division(),second);
    assert.deepEqual(division(),third);
    adapter.dispose();

    await open(doc,failure);
    division();
    const lastGood=division(), bad=division();
    assert.equal(bad.stop.reason,'exception');
    assert.equal(bad.vars.Value,'DivisionByZero');
    assert.equal(bad.visit,3);
    assert.deepEqual(division('reverseContinue'),lastGood);
    assert.deepEqual(division(),bad);
    adapter.dispose();

    await open(many.doc,long);
    for (let i=0;i<71;i++) division();
    const last=division();
    assert.equal(last.visit,72);
    assert.equal(last.earlier.length,64);
    assert.match(last.earlier[0].name,/^Visit 71 · event \d+ · iteration 0$/);
    assert.match(last.earlier.at(-1).name,/^Visit 8 ·/);
    adapter.dispose();

    // Synthetic control for a truncated recording with a dormant visit.
    // Expanding an earlier record uses the original event's field reference.
    const pack={...divs[0],operation:'Pack',value:'1 fields',fields:['int 8']};
    const skip={...divs[0],phase:'skipped',operation:'Pack',value:''};
    await open(doc,{events:[pack,skip,{...pack,fields:['int 9']}],failure:null,truncated:true});
    send('continue');
    const ref=send('scopes').scopes.at(-1).variablesReference;
    const prior=rows(ref);
    assert.equal(prior.length,1);
    assert.equal(rows(prior[0].variablesReference)[0].value,'int 8');
    send('stepBack');
    assert.deepEqual(rows(ref),[]);
    assert(!rows(1).some(v=>v.name==='Recorded visit'));
    adapter.dispose();

    const recorded=await require('../client/giveApplication').snapshot(api,app.doc,app.manifest);
    assert.equal(recorded.events.filter(e=>e.operation.endsWith('WriteLine')).length,1);
    await open(app.doc,recorded);
    division(); division();
    const repeated=division();
    assert.deepEqual(repeated.earlier.map(r=>r.value),['settled','settled']);
    assert(!repeated.earlier.some(r=>r.name.includes('iteration')));
    division();
    send('continue');
    assert.match(send('stackTrace').stackFrames[0].name,/Process exit/);
    division('reverseContinue');
    assert.deepEqual(division('reverseContinue'),repeated);
    adapter.dispose();
    console.log('PASS repeated Fold visits, same-position operations, bounded history, fault rewind and one Console write');
}

const dir=fs.mkdtempSync(path.join(os.tmpdir(),'give-visits-'));
const launchers=Object.fromEntries(['exec','execSync','execFile','execFileSync','spawn','spawnSync','fork']
    .map(key=>[key,child[key]]));
test(dir).catch(error=>{console.error(error);process.exitCode=1;}).finally(()=>{
    Object.assign(child,launchers);
    fs.rmSync(dir,{recursive:true,force:true});
});
