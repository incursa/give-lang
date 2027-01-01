// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Build Library and RecordRunner in Release. Run with node on a POSIX host.
// Each Console fixture runs once. Navigation must work without child processes.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {PassThrough} = require('node:stream');
const child = require('node:child_process');
const root = path.resolve(__dirname,'../../..');

function invoke(project, name, args, input='') {
    const dll = path.join(root,'Experiments',project,'bin/Release/net10.0',name+'.dll');
    const run = child.spawnSync('dotnet',[dll,...args],{input,encoding:'utf8',stdio:['pipe','pipe','pipe','pipe']});
    assert.ifError(run.error);
    assert.equal(run.signal,null);
    return run;
}

function doc(file) {
    const text = fs.readFileSync(file,'utf8'), lines = text.split(/\r?\n/);
    return {uri:{fsPath:file}, version:1, lineCount:lines.length, lineAt:i=>({text:lines[i]}),
        getText:()=>text, positionAt(offset) {
            const before = text.slice(0,offset).split('\n');
            return {line:before.length-1,character:before.at(-1).length};
        }};
}

function record(dir, relative, input, exit, output) {
    const file = path.join(root,relative);
    const build = invoke('Library','Monad.Library',['project-observed',file]);
    assert.equal(build.status,0,build.stderr);
    const plan = path.join(dir,'plan.json');
    fs.writeFileSync(plan,build.stdout);
    const run = invoke('RecordRunner','RecordRunner',['--observe',plan,'-'],input);
    assert.equal(run.status,exit,run.stderr);
    assert.equal(run.stdout,output);
    return {doc:doc(file), manifest:fs.readFileSync(file+'.json','utf8'), exit,
        wire:build.output[3]+run.output[3], output:Buffer.byteLength(output)};
}

async function test(dir) {
    const receipt = record(dir,'examples/learn/Receipt.gv','0',3,'Pencil order\nEnter a positive box count.\n');
    const prompt = record(dir,'Experiments/ConsoleChecks/Prompt.gv','',1,'Name? ');
    const square = doc(path.join(root,'Experiments/Editor/examples/Squares.gv'));
    const compiled = invoke('Library','Monad.Library',['project-build-trace',square.uri.fsPath]);
    assert.equal(compiled.status,0,compiled.stderr);
    const build = JSON.parse(compiled.stdout);
    const planned = invoke('Library','Monad.Library',['project-trace',square.uri.fsPath]);
    assert.equal(planned.status,0,planned.stderr);
    const plan = path.join(dir,'square.json');
    fs.writeFileSync(plan,planned.stdout);
    const execution = invoke('RecordRunner','RecordRunner',['--trace',plan,'-'],'4');
    assert.equal(execution.status,0,execution.stderr);
    const runtime = JSON.parse(execution.stdout);

    // Load the adapter only after closing off every process-launch route.
    for (const key of ['exec','execSync','execFile','execFileSync','spawn','spawnSync','fork'])
        child[key] = ()=>assert.fail('Replay attempted '+key);
    const history = require('../client/giveApplication');
    const {register} = require('../client/giveReplay');
    const listen = ()=>({dispose(){}});
    let factory, adapter, source, id=0;
    const sent=[];
    const api = {
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class { event=handler=>{this.fire=handler;}; dispose(){} },
        DebugAdapterInlineImplementation:class { constructor(a) { adapter=a; } },
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},
            startDebugging(_,configuration){
                factory.createDebugAdapterDescriptor({configuration});
                adapter.onDidSendMessage(m=>sent.push(m));
                return true;
            }},
        SymbolKind:{Function:11},
        commands:{executeCommand:async()=>{
            const offset=source.getText().indexOf('main(');
            return [{name:'main',kind:11,selectionRange:{start:source.positionAt(offset)}}];
        }}
    };
    const replay=register(api,{subscriptions:[]});
    function request(command,args={},ok=true) {
        sent.length=0;
        adapter.handleMessage({seq:++id,type:'request',command,arguments:args});
        assert.equal(sent[0].success,ok,sent[0].message);
        return sent[0].body;
    }
    const values=()=>Object.fromEntries(request('variables',{variablesReference:1}).variables.map(v=>[v.name,v.value]));
    const frame=()=>request('stackTrace').stackFrames[0];
    const breaks=(...breakpoints)=>request('setBreakpoints',{source:{path:source.uri.fsPath},breakpoints}).breakpoints;
    async function open(trace) {
        assert(await replay(source,trace));
        request('initialize');
        request('launch');
        request('configurationDone');
    }
    async function application({doc,manifest,wire,exit,output}) {
        source=doc;
        const capture=history.capture(), stream=new PassThrough();
        capture.attach(stream);
        stream.end(wire);
        capture.output(output);
        capture.complete(doc,manifest,{consoleApp:true},exit,'',exit===1);
        const trace=await history.snapshot(api,doc,manifest);
        await open(trace);
        return trace;
    }

    const trace=await application(receipt);
    const writes=trace.events.filter(e=>e.operation.endsWith('WriteLine'));
    assert.deepEqual(writes.map(e=>e.phase),['settled','skipped','settled']);
    const [first,skip,last]=writes;
    const points=breaks(first,skip,last,{line:7},{line:7,column:skip.column+1});
    assert.deepEqual(points.map(b=>b.verified),[true,false,true,false,false]);
    assert.match(points[1].message,/guard.*Learn\.main #\d+ .*WriteLine.*Receipt\.gv:7:9/);
    assert.equal(points[3].message,points[1].message);
    assert.match(points[4].message,/No operation/);
    request('continue');
    assert.equal(frame().line,5);
    request('next');
    assert.match(sent.at(-1).body.description,/guard/);
    const skipped=values();
    assert.equal(skipped.Source,'Receipt.gv:7:9');
    assert.match(skipped.Reason,/guard/);
    request('continue');
    assert.equal(frame().line,10);
    request('stepBack');
    request('stepBack');
    assert.deepEqual(values(),skipped);
    request('reverseContinue');
    assert.equal(frame().line,5);
    history.forget(source);
    request('variables',{variablesReference:1},false);
    assert.equal(sent.at(-1).event,'terminated');
    await assert.rejects(replay(source,trace),/saved run has changed/);
    adapter.dispose();

    await application(prompt);
    const [failed,blocked]=breaks({line:6},{line:7});
    assert(failed.verified && !blocked.verified);
    assert.match(blocked.message,/dependency fault.*Prompt\.gv:7:/);
    request('continue');
    assert.equal(sent.at(-1).body.reason,'exception');
    assert.equal(frame().line,6);
    assert.match(values().Reason,/raised a fault/);
    request('next');
    assert.equal(values().Phase,'propagated');
    assert.match(values().Reason,/dependency fault/);
    request('reverseContinue');
    assert.equal(frame().line,6);
    adapter.dispose();

    source=square;
    await open(build);
    const [mul,live]=breaks({line:5},{line:12});
    assert(mul.verified && !live.verified);
    assert.match(live.message,/No compiler evaluation/);
    request('continue');
    assert.equal(values().Calculation,'5 × 5 → 25');
    assert.equal(values().Source,'Squares.gv:5:12');
    request('next');
    request('reverseContinue');
    assert.equal(values().Calculation,'5 × 5 → 25');
    adapter.dispose();

    // The same source expression is evaluated with a different input at runtime.
    await open(runtime);
    assert(breaks({line:5})[0].verified);
    request('continue');
    assert.equal(values().Stage,'Scalar execution');
    assert.equal(values().Source,'Squares.gv:5:12');
    assert.equal(values().Value,'16');
    request('next');
    assert.equal(values().Value,'41');
    request('reverseContinue');
    assert.equal(values().Value,'16');
    adapter.dispose();

    // Synthetic controls for partial evidence and multiple visits to one site.
    const mulEvent=runtime.events.find(e=>e.operation==='Mul');
    const skipEvent={...mulEvent,phase:'skipped',value:''};
    await open({...runtime,truncated:true,events:[runtime.events[0],skipEvent,mulEvent,skipEvent]});
    const [mixed,absent]=breaks({line:5},{line:13});
    assert(mixed.verified && !absent.verified);
    assert.match(absent.message,/recorded prefix/);
    request('continue');
    assert.equal(values().Value,'16');
    request('next');
    assert.match(values().Reason,/guard/);
    request('reverseContinue');
    assert.equal(values().Value,'16');
    source.version++;
    request('stackTrace',{},false);
    assert.equal(sent.at(-1).event,'terminated');
    adapter.dispose();
    await assert.rejects(replay({...source,getText:()=>source.getText()+' '},build),/different source/);
    console.log('PASS guard and fault explanations, compiler and runtime identity, offline reverse and stale evidence');
}

const dir = fs.mkdtempSync(path.join(os.tmpdir(),'give-reasons-'));
test(dir).catch(error=>{console.error(error);process.exitCode=1;})
    .finally(()=>fs.rmSync(dir,{recursive:true,force:true}));
