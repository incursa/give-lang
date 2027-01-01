// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// From the checkout root: node Experiments/Editor/tests/applicationReplay.cjs
// Real Give processes with a simulated editor. Count every child launched by
// the client, including any accidental extra process on forward/rewind.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const child = require('node:child_process');
const root = path.resolve(__dirname,'../../..');
const spawn = child.spawn;
let launched = 0;
child.spawn = (...args)=>{ ++launched; return spawn(...args); };
const {runCommand} = require('../client/give');
child.spawn = spawn;
const profiles = require('../client/profile');
const history = require('../client/giveApplication');
const {register} = require('../client/giveReplay');

async function test(dir) {
    const errors = [], sent = [], listeners = new Set();
    const listen = cb=>{ listeners.add(cb); return {dispose:()=>listeners.delete(cb)}; };
    let factory, adapter, session, active, simulateInput;
    const api = {
        EventEmitter:class {
            event = callback=>{this.fire=callback;};
            dispose() {}
        },
        SymbolKind:{Function:11},ViewColumn:{Beside:2},ExtensionMode:{Test:3},ProgressLocation:{},env:{},
        workspace:{isTrusted:true,textDocuments:[],getWorkspaceFolder(){},
            onDidChangeTextDocument:listen,onDidCloseTextDocument:listen,openTextDocument:async doc=>doc},
        window:{withProgress:(_,fn)=>fn({report(){}},{onCancellationRequested:()=>({dispose(){}})}),
            visibleTextEditors:[],showErrorMessage:async err=>errors.push(err),showTextDocument:async()=>{},
            createTerminal:({pty})=>{simulateInput(pty);return {show:()=>pty.open()};}},
        commands:{executeCommand:async(cmd,uri)=>{
            assert.equal(cmd,'vscode.executeDocumentSymbolProvider');
            assert.equal(uri,active.uri);
            return [{kind:11,name:'main',selectionRange:{start:active.start}}];
        }},
        DebugAdapterInlineImplementation:class { constructor(a) {adapter=a;} },
        debug:{registerDebugAdapterDescriptorFactory(type,f){factory=f;},
            startDebugging(_,configuration){
                session = {configuration};
                factory.createDebugAdapterDescriptor(session);
                adapter.onDidSendMessage(m=>sent.push(m));
                return true;
            }}
    };
    const replay = register(api,{subscriptions:[]});
    const context = {extensionPath:path.resolve(__dirname,'../client')};
    const messages = {append(){},appendLine(){},show(){}};
    const doc = (file,binding)=>{
        const text = fs.readFileSync(file,'utf8');
        const lines = text.split(/\r?\n/);
        const line = lines.findIndex(s=>s.includes('main('));
        const d = {version:1,uri:{scheme:'file',fsPath:file,toString:()=>file},fileName:file,
            lineCount:lines.length,lineAt:i=>({text:lines[i]}),getText:()=>text,
            positionAt(offset) {
                const before=text.slice(0,offset).split('\n');
                return {line:before.length-1,character:before.at(-1).length};
            },
            start:{line,character:lines[line].indexOf('main(')},binding};
        profiles.projects.set(d,fs.readFileSync(file+'.json','utf8'));
        return d;
    };
    const invoke = (d,mode,input)=>{
        active = d;
        const client = {sendRequest:async()=>{ assert.equal(mode,false); return d.binding; }};
        return runCommand(api,context,client,async()=>({source:d.fileName,cwd:root}),d,input,mode,messages,replay);
    };
    let seq=0;
    function send(command,args={}) {
        sent.length=0;
        adapter.handleMessage({seq:++seq,type:'request',command,arguments:args});
        assert.equal(sent[0].success,true,sent[0].message);
        return sent[0].body;
    }
    const frame = ()=>send('stackTrace').stackFrames[0];
    const info = ()=>Object.fromEntries(send('variables',{variablesReference:1}).variables.map(v=>[v.name,v.value]));
    async function inspect(d) {
        const count=launched;
        assert(await invoke(d,'last'),errors.at(-1));
        assert.equal(launched,count);
        assert.equal(session.configuration.name,'Give last run');
        send('initialize'); send('launch'); send('configurationDone');
        assert.deepEqual([frame().line,frame().column],[d.start.line+1,d.start.character+1]);
        assert.equal(send('setBreakpoints',{source:{path:d.fileName},breakpoints:[{line:frame().line}]}).breakpoints[0].verified,false);
        const first=info();
        send('continue');
        assert.match(frame().name,/Process exit/);
        const last=info();
        send('stepBack');
        const previous=info();
        send('reverseContinue');
        assert.deepEqual(info(),first);
        assert.equal(launched,count);
        return {first,last,previous};
    }

    function breakpoints(d,...points) {
        return send('setBreakpoints',{source:{path:d.fileName},
            breakpoints:points.map(p=>typeof p==='number'?{line:p}:p)}).breakpoints.map(b=>b.verified);
    }
    const split=path.join(dir,'Split.gv');
    const chain=Array.from({length:150},(_,i)=>'var v'+i+' = '+(i?'v'+(i-1):'n')+' + 1;').join('\n');
    fs.writeFileSync(split,'namespace Lessons;\nprivate int Chain(int n){\n'+chain+
        '\nreturn v149;\n}\npublic int main(int n){\n  return Chain(n);\n}\n');
    fs.writeFileSync(split+'.json',JSON.stringify({schema:'give.project.v3',source:'Split.gv'}));
    const model=JSON.parse(child.execFileSync(path.join(root,'give'),['plan',split],{cwd:root}));
    assert.equal(model.schema,'give.transform.v1');
    const retained=doc(split,{consoleApp:false,inputs:1,output:'int'});
    assert.equal(await invoke(retained,'last'),undefined);
    assert.match(errors.pop(),/No completed run/);
    assert.equal(launched,0);
    const outputText=await invoke(retained,false,'4');
    assert(outputText,errors.at(-1));
    assert.equal(Number(JSON.parse(outputText)),154);
    const run = await inspect(retained);
    assert.equal(run.previous.Value,'154');
    assert.equal(run.first['Stdin submitted'],'1 byte');
    assert.equal(run.last.Result,'154');
    assert.equal(run.last.Value,'0');
    const additions=adapter.trace.events.filter(e=>e.operation==='Add');
    assert.equal(additions.length,150);
    assert(additions.some(e=>e.function.includes('.Continuation.')));
    for (const [i,e] of additions.entries()) {
        assert.equal(e.line,3+i);
        assert.equal(retained.lineAt(e.line-1).text.slice(e.column-1,e.endColumn-1),(i?'v'+(i-1):'n')+' + 1');
    }
    const point=i=>({line:additions[i].line,column:additions[i].column});
    assert.deepEqual(breakpoints(retained,point(0),point(149)),[true,true]);
    send('continue'); assert.equal(frame().line,3);
    send('continue'); assert.equal(frame().line,152);
    send('reverseContinue'); assert.equal(frame().line,3);
    adapter.dispose();
    await inspect(retained);
    for (const callback of listeners) callback({document:retained,contentChanges:[{}]});
    assert.equal(sent.at(-1).event,'terminated');
    retained.version++;
    assert.equal(await invoke(retained,'last'),undefined);
    assert.match(errors.pop(),/No completed run/);
    assert.equal(launched,1);

    const receipt=doc(path.join(root,'examples/learn/Receipt.gv'),{consoleApp:true,inputs:1,output:'int'});
    const output=await invoke(receipt,false,'0');
    const refused=await inspect(receipt);
    assert.equal(refused.last.Value,'3');
    const writes=adapter.trace.events.filter(e=>e.operation.endsWith('WriteLine'));
    assert.deepEqual(breakpoints(receipt,...writes),[true,false,true]);
    send('continue'); assert.equal(frame().line,5);
    send('continue'); assert.equal(frame().line,10);
    send('reverseContinue'); assert.equal(frame().line,5);
    assert.deepEqual(writes.map(e=>e.phase),
        ['settled','skipped','settled']);
    assert.equal(refused.last['Stdout received'],Buffer.byteLength(output)+' bytes');
    adapter.dispose();
    api.workspace.isTrusted=false;
    assert.equal(await invoke(receipt,'last'),undefined);
    assert(errors.pop());
    api.workspace.isTrusted=true;
    assert.equal(launched,2);

    const prompt=doc(path.join(root,'Experiments/ConsoleChecks/Prompt.gv'),
        {consoleApp:true,inputs:0,output:'int',consoleInput:true});
    const secret='Z🪁ö';
    simulateInput = pty=>{
        let display='';
        pty.onDidClose(()=>pty.close());
        pty.onDidWrite(s=>{
            display+=s;
            if (display.endsWith('Name? ')) pty.handleInput(secret+'\r');
            if (display.endsWith('Count? ')) pty.handleInput('7\r');
        });
    };
    const answer=await invoke(prompt,false);
    assert.equal(answer,'Name? Count? '+secret+': 7');
    const live=await inspect(prompt);
    assert.equal(live.last['Stdin submitted'],Buffer.byteLength(secret+'\n7\n')+' bytes');
    assert.equal(live.last['Stdout received'],Buffer.byteLength(answer)+' bytes');
    const recording=adapter.trace;
    assert(!JSON.stringify([recording,session]).includes(secret));
    assert.deepEqual(recording.events.filter(e=>e.operation.startsWith('host.')).map(e=>e.line),[5,6,7,8,9,10,11]);
    assert.deepEqual(breakpoints(prompt,...recording.events.filter(e=>e.operation.endsWith('ReadLine'))),[true,true]);
    send('continue'); assert.equal(frame().line,6);
    send('continue'); assert.equal(frame().line,8);
    assert.match(frame().name,/ReadLine$/);
    send('reverseContinue'); assert.equal(frame().line,6);
    assert(recording.events.findIndex(e=>e.inputBytes>0)>0);
    adapter.dispose();
    assert.equal(launched,3);
    history.forget(prompt);
    await assert.rejects(replay(prompt,recording),/saved run has changed/);
    await assert.rejects(replay(receipt,recording),/saved run has changed/);

    const capped=history.capture();
    for(let i=0;i<1000;i++) capped.output(4);
    capped.complete(prompt,profiles.projects.get(prompt),prompt.binding,0,'');
    const prefix=await inspect(prompt);
    assert.equal(prefix.last['Stdout received'],'4000 bytes');
    assert.equal(prefix.previous.Value,'744 further pipe events');
    assert(Object.isFrozen(adapter.trace.events[0]));
    adapter.dispose();
    assert.equal(listeners.size,0);
    assert.equal(launched,3);
    const resolve=api.commands.executeCommand;
    api.commands.executeCommand=async()=>[];
    assert.equal(await invoke(prompt,'last'),undefined);
    assert.match(errors.pop(),/unambiguous main/);
    api.commands.executeCommand=resolve;
    const old=profiles.projects.get(prompt);
    profiles.projects.set(prompt,old+' ');
    assert.equal(await invoke(prompt,'last'),undefined);
    assert.match(errors.pop(),/Save the source/);
    profiles.projects.set(prompt,old);
    assert.equal(launched,3);

    // A failed new launch cannot expose an older successful run.
    assert.equal(await invoke(receipt,false,'invalid decimal'),undefined);
    assert.match(errors.pop(),/exited with status/);
    assert.equal(await invoke(receipt,'last'),undefined);
    assert.match(errors.pop(),/No completed run/);
    assert.equal(launched,4);

    // A real failing invocation keeps its prefix, including the first write.
    assert.equal(await invoke(prompt,false,''),undefined);
    assert.match(errors.pop(),/exited with status/);
    assert(await invoke(prompt,'last'));
    send('initialize'); send('launch'); send('configurationDone');
    send('continue');
    assert.equal(frame().line,6);
    assert.equal(info().Phase,'fault');
    assert.equal(info().Outcome,'Application failed');
    assert.equal(launched,5);
    adapter.dispose();
    assert.deepEqual(errors,[]);
    console.log('PASS retained transform, Console exit, interactive UTF-8, bounded last-run replay, no duplicate launch, edit and trust checks');
}

const dir=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'give-last-'));
test(fs.realpathSync(dir)).catch(e=>{console.error(e);process.exitCode=1;})
    .finally(()=>fs.rmSync(dir,{recursive:true,force:true}));
