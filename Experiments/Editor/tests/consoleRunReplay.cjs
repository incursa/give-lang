// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Use the actual extension command, LSP, checked plan and child channel.
// Only the VS Code document, terminal and DAP interfaces are simulated.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {spawn} = require('node:child_process');
const {once} = require('node:events');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');
const {compile,barrier,file,fixture} = require('./linkedFixture.cjs');
const profiles = require('../client/profile');
const operations = require('../client/giveOperations');
const {hash} = require('../client/linkedLocations');
const runner = require('../client/giveRunner');
const root = path.resolve(__dirname,'../../..');
const context = {extensionPath:path.resolve(__dirname,'../client')};
const lesson = path.join(root,'examples/learn/ConsoleLibrary');
const read = name=>fs.readFile(path.join(lesson,name),'utf8');
const launch = runner.launch;
let starts=0, held, wire, lose;
runner.launch=async (options,token,timeout,capture)=>{
    starts++;
    assert(options.consolePlan);
    assert.equal(options.replay,undefined);
    const chunks = [];
    if (capture) {
        const attach=capture.attach;
        capture.attach=(fd,retained)=>{
            fd.on('data',d=>chunks.push(d));
            if (!lose) attach(fd,retained);
        };
    }
    try { return await launch(options,token,timeout,capture); }
    finally {
        wire=Buffer.concat(chunks).toString('utf8');
        if (held) {
            const h=held;
            held=undefined;
            h.enter();
            await h.released;
        }
    }
};
require('../client/consoleProject');
const {runCommand}=require('../client/give');
runner.launch=launch;

async function exercise(lsp,dir) {
    const {api,docs,sessions,edits,creates,disk,start,begin,selections}=fixture();
    const token={isCancellationRequested:false,onCancellationRequested:()=>({dispose(){}})};
    api.ExtensionMode={Test:1};
    api.SymbolKind={Function:1};
    api.window.withProgress=(_,fn)=>fn({report(){}},token);
    const errors=[];
    api.window.showErrorMessage=async message=>{errors.push(message);};
    const paths=async(_,ctx,doc)=>({cwd:root,source:doc.fileName});
    let reply,requests=0,rendered='',prompt=0;
    const client={sendRequest:async(method,params)=>{
        assert.equal(method,'monadsharp/giveConsolePlan');
        assert.equal(params.record,true);
        requests++;
        return reply=await lsp.sendRequest(method,params);
    }};
    const log={append:s=>{rendered+=s;},appendLine(){},show(){}};
    const descriptor=d=>({uri:d.uri.toString(),version:d.version});
    let count=0;
    async function setup(name,pin=false,replace=x=>x,sidecar=true) {
        profiles.clearPackage();
        for (const d of docs.splice(0)) {
            if (d.uri.scheme==='file')
                await lsp.sendNotification('textDocument/didClose',{textDocument:descriptor(d)});
            profiles.projects.delete(d);
        }
        const base=path.join(dir,'pair '+(++count));
        async function open(folder,text,withProject) {
            await fs.mkdir(path.join(base,folder),{recursive:true});
            const filename=path.join(base,folder,'Same.gv'),uri=file(filename);
            const manifest=JSON.stringify({schema:'give.project.v3',source:'Same.gv'});
            await fs.writeFile(filename,'\uFEFF'+text);
            const d={uri,fileName:filename,languageId:'monadsharp',version:1,getText:()=>text,
                lineAt:i=>({text:text.split(/\r?\n/)[i]})};
            docs.push(d);
            await lsp.sendNotification('textDocument/didOpen',{textDocument:{...descriptor(d),languageId:d.languageId,text}});
            if (withProject) {
                await fs.writeFile(filename+'.json',manifest);
                await lsp.sendRequest('monadsharp/giveProject',{textDocument:descriptor(d),manifest});
                profiles.projects.set(d,manifest);
            }
            profiles.members.add(d);
            return d;
        }
        const marked=t=>'// 📎\r\n'+t.replace(/\r?\n/g,'\r\n');
        const caller=await open('caller',marked(replace(await read(name+'.gv'))),true);
        const text=marked(await read('Steps.gv'));
        const library=await open('helper',text,sidecar);
        const modules=[],pins=[],views=new Map();
        let where=library.fileName;
        if (pin) {
            profiles.members.delete(library);
            const bytes=compile('pack','Lesson.Steps',library.fileName),sha256=hash(bytes);
            const uri=file(path.join(base,'steps.json'));
            await fs.writeFile(uri.fsPath,bytes);
            modules.push({sha256,bytes:Buffer.from(bytes).toString('base64')});
            pins.push({uri,sha256});
            const key='/'+sha256+'/0.gv.txt';
            views.set(key,text);
            where='give-module:'+key;
            docs.push({uri:api.Uri.parse(where),getText:()=>text});
        }
        const binding=await lsp.sendRequest('monadsharp/givePackage',{
            textDocuments:[...profiles.members].reverse().map(descriptor),library:{modules,recordEntries:[]}});
        assert(binding.valid);
        profiles.binding={id:binding.id,pins,views,consoleCaller:caller};
        api.commands={async executeCommand(command,uri) {
            assert.equal(command,'vscode.executeDocumentSymbolProvider');
            assert.equal(uri,caller.uri);
            const row=caller.getText().split(/\r?\n/),line=row.findIndex(s=>s.includes(' main('));
            return [{name:'main',kind:1,selectionRange:{start:{line,character:row[line].indexOf('main')}}}];
        }};
        async function run(input) {
            rendered='';
            return runCommand(api,context,client,paths,caller,input,false,log,start);
        }
        async function replay(ok=true) {
            const before=[starts,requests,prompt,sessions.length];
            const result=await runCommand(api,context,client,paths,caller,undefined,'last',log,start);
            assert.equal(!!result,ok,errors.at(-1) ?? 'expected a completed run');
            assert.deepEqual([starts,requests,prompt,sessions.length],[...before.slice(0,3),before[3]+Number(ok)]);
            if (ok) {
                const s=sessions.at(-1);
                await begin(s);
                return s;
            }
        }
        return {caller,library,where,pin:pins[0],run,replay};
    }
    async function inspect(s) {
        const records=[];
        let total=Infinity;
        do {
            if (records.length) await s.send('next');
            const info=await s.vars();
            total=Number(info.Event.split('/')[1]);
            assert(total>0 && total<80);
            const {stackFrames}=await s.send('stackTrace');
            records.push({...info,frames:stackFrames});
        } while (records.length<total);
        await s.send('stepBack');
        assert.equal((await s.vars()).Event,records.at(-2).Event);
        return records;
    }
    const first='First: ', second=first+'Result: 15\nSecond: ', good=second+'Total: 23\n';
    const saved=JSON.parse(await read('Ask.gv.tests.json')).cases;
    const cases=[
        ...saved.map(({input,stdout,failure},i)=>[input,stdout,failure?(i===2?'helper1':'caller'):null,i===2?1:2]),
        ['5\n2147483638\n',second,'helper2',2],
        ['',first,'ReadLine',1],['\n',first,'ParseInt',1],
        ['5\n',second,'ReadLine',2],['5\n\n',second,'ParseInt',2],
        ['5\n8',good,null,2],['5\r\n8\r\nunread-tail-📎',good,null,2]
    ];
    function redacted(session) {
        const publicData=JSON.stringify([session.session.configuration,session.messages,session.adapter.trace]);
        for (const content of [publicData,wire]) for (const word of [
            'First: ','Second: ','Total: ','Result: ','2147483633','2147483638','unread-tail-'])
            assert(!content.includes(word),'Console content escaped the terminal');
    }
    for (const pinned of [false,true]) {
        const c=await setup('Ask',pinned);
        await c.replay(false);
        for (const [input,expected,fault,reads] of cases) {
            const before=starts;
            const answer=await c.run(input);
            assert.equal(starts,before+1);
            assert.equal(hash(rendered),hash(expected),'exact output prefix');
            assert.equal(answer===undefined,!!fault);
            const s=await c.replay();
            const records=await inspect(s);
            const applied=records.filter(e=>e.Phase==='fault' || e.Phase==='settled');
            assert.equal(applied.filter(e=>e.Operation.endsWith('Console.ReadLine')).length,reads);
            const failure=records.find(e=>e.Phase==='fault');
            assert.equal(!!failure,!!fault);
            if (fault) {
                const helper=fault.startsWith('helper');
                assert(failure.Operation.endsWith(helper || fault==='caller' ? ' Add' : fault));
                assert.equal(failure.frames[0].source.path,helper ? c.where : c.caller.fileName);
                if (helper) {
                    assert.equal(failure.frames.length,2);
                    assert.equal(failure.frames[1].source.path,c.caller.fileName);
                    assert.equal(failure.frames[1].line,fault==='helper1'?12:15);
                    assert(records.some(e=>e.Phase==='propagated' && e.Operation.endsWith('call.Lesson.Steps.Advance')));
                }
                if (fault==='caller') {
                    assert.equal(failure.frames.length,1);
                    assert.equal(failure.frames[0].line,15);
                    assert.equal(applied.filter(e=>e.Operation.endsWith('call.Lesson.Steps.Advance')).length,2);
                }
            } else {
                const visits=applied.filter(e=>e.Operation.endsWith(' Add') && e.frames.length===2);
                assert.deepEqual(visits.map(e=>e.frames[1].line),[12,15]);
                assert.deepEqual(visits.map(e=>Number(e['Recorded visit'])),[1,2]);
                assert.notEqual(visits[0].Activation,visits[1].Activation);
                assert.equal(applied.filter(e=>e.Load).length,3);
            }
            assert(!records.some(e=>e.Operation.includes('Twice') || e.Operation.includes('Advance(-5)')));
            const last=records.at(-1);
            assert(last.Operation.endsWith('Process exit'));
            assert.equal(last.Value,fault?'1':'0');
            assert.equal(!!last.Outcome,!!fault);
            assert.equal(last['Stdin submitted'],require('../client/giveApplication').bytes(Buffer.byteLength(input)));
            redacted(s);
            await s.send('disconnect');
            assert.equal(s.ended(),1);
            assert.equal(starts,before+1);
        }
        // Open the completed history again. Break on the same library
        // expression twice. Reverse to the first admission without a Run.
        const older=starts;
        const a=await c.replay(),b=await c.replay();
        const point=(session,file,line,column)=>session.send('setBreakpoints',{source:{path:file},breakpoints:[{line,column}]})
            .then(r=>r.breakpoints[0].verified);
        assert.equal(await point(a,c.where,9),false); // build-time initializer
        assert.equal(await point(a,c.caller.fileName,6),false);
        assert.equal(await point(a,c.where,13,12),true);
        for (const [action,where] of [['continue',12],['continue',15],['reverseContinue',12]]) {
            await a.send(action);
            const {stackFrames}=await a.send('stackTrace');
            assert.equal(stackFrames[0].source.path,c.where);
            assert.equal(stackFrames[1].line,where);
        }
        assert((await b.vars()).Event.startsWith('1/'));
        await a.send('disconnect');
        assert.equal(b.ended(),0);
        api.debug.activeDebugSession=b.session;
        await point(b,c.where,13,12);
        await b.send('continue');
        await start.showSite();
        assert.equal(selections.at(-1)[0],pinned?c.where:c.library.uri.toString());
        assert.equal(starts,older);
        // Loss of the new private stream retires a completed prior run.
        lose=true;
        await c.run('5\n8\n');
        lose=false;
        assert.equal(b.ended(),1);
        assert.equal(hash(rendered),hash(good));
        await c.replay(false);
        const r=await setup('Report',pinned);
        await r.run('2147483647');
        const seven=await r.replay(),v=await inspect(seven);
        assert.equal(v.at(-1).Value,'7');
        assert(!v.at(-1).Outcome);
        assert(!v.some(e=>e.frames[0].source.path===r.where || e.Phase==='fault'));
        await seven.send('disconnect');
        api.window.showInputBox=async()=>{prompt++;return undefined;};
        const already=starts;
        await r.run();
        assert.equal(starts,already);
        await r.replay(false);
    }
    console.log('PASS Console Run and replay · source and pin, 22 Ask paths, Report 7, cancellation, reverse, no repeated I/O');

    // Check both halves of the actual private observation independently.
    const c=await setup('Ask');
    await c.run('5\n8\n');
    const privatePlan=Buffer.from(reply.bytes,'base64');
    const siteMap=()=>structuredClone(reply.sites);
    const [caller,library]=[c.caller.getText(),c.library.getText()];
    const validate=map=>operations.consoleSites(map,privatePlan,profiles.binding.id,null,[caller,library]);
    const map=validate(siteMap());
    const readWire=()=>JSON.parse(wire.split('\n')[1]);
    assert(operations.decodeConsole(wire,map));
    assert(!operations.decodeConsole(wire.slice(0,-1),map));
    assert(!operations.decodeConsole(wire+wire,map));
    for (const change of [
        t=>t.id+='-stale', t=>t.module='0'.repeat(64), t=>t.documents.reverse(),
        t=>t.plan='1'.repeat(64),t=>t.methods.pop(),t=>t.methods[0].document=3,
        t=>t.methods[0].slots[0]=[4,1], // low surrogate of the paper clip
        t=>t.methods[0].slots[0]=[5,1]  // split CRLF
    ]) {
        const t=siteMap();
        change(t);
        assert.throws(()=>validate(t));
    }
    for (const change of [
        t=>t.plan='2'.repeat(64),t=>t.truncated=true,
        t=>{t.truncated=true;t.activations=null;t.eventActivations=null;},
        t=>t.eventActivations.pop(),t=>t.events[0].operation='Other',
        t=>t.events[1].phase='value',t=>t.activations[1].slot=1,
        t=>t.activations[4].parent=4.5,t=>t.events[2].slot=81,
        t=>t.eventActivations[5]=1,
        t=>{t.events.pop();t.eventActivations.pop();}
    ]) {
        const t=readWire();
        change(t);
        assert(!operations.decodeConsole('give.editor.retained.v2\n'+JSON.stringify(t)+'\n',map));
    }
    const observed=await c.replay();
    // A full replacement invalidates even unchanged bytes and restored
    // decoded text. The check does not depend on a watcher notification.
    async function replace(file) {
        await fs.copyFile(file,file+'.copy');
        await fs.rename(file+'.copy',file);
    }
    await replace(c.library.fileName+'.json');
    await observed.send('stackTrace',{},false);
    assert.equal(observed.ended(),1);
    await c.replay(false);
    const missing=await setup('Ask',false,x=>x,false);
    await missing.run('5\n8\n');
    const open=await missing.replay();
    creates.fire(file(missing.library.fileName+'.json'));
    assert.equal(open.ended(),1);
    await missing.replay(false);
    const old=await setup('Ask',true);
    await old.run('5\n8\n');
    const active=await old.replay();
    await replace(old.pin.uri.fsPath);
    await active.send('next',{},false);
    assert.equal(active.ended(),1);
    await old.replay(false);
    await old.run('5\n8\n');
    const detached=await old.replay();
    disk.fire(old.pin.uri);
    assert.equal(detached.ended(),1);
    await old.replay(false);
    const late=await setup('Ask');
    const hold=held=barrier();
    const pending=late.run('5\n8\n');
    await hold.entered;
    edits.fire({document:late.library,contentChanges:[{}]});
    hold.release();
    assert.equal(hash(await pending),hash(good));
    await late.replay(false);
    await late.run('5\n8\n');
    const before=await late.replay();
    const fresh=await setup('Ask');
    assert.equal(before.ended(),1);
    await fresh.replay(false);
    const swapped=await setup('Ask',false,s=>s.replace('Seed = Advance(-5)','Seed = 5'));
    await swapped.run('5\n8\n');
    const literal=await swapped.replay();
    const loads=t=>t.filter(e=>e.Load && e.Operation.endsWith('Learn.Seed')).length;
    assert.equal(loads(await inspect(literal)),1);
    await literal.send('disconnect');
    const runtime=await setup('Ask',false,s=>s.replace(' + Seed',' + Advance(-5)'));
    await runtime.run('5\n8\n');
    const extra=await runtime.replay();
    const records=await inspect(extra);
    assert.equal(loads(records),0);
    assert.equal(records.filter(e=>e.Operation.endsWith('call.Lesson.Steps.Advance')).length,3);
    assert.equal(hash(rendered),hash(good));
    await extra.send('disconnect');
    const constant=await setup('Ask',false,s=>s.replace(' + Seed',' + 5'));
    await constant.run('5\n8\n');
    const none=await constant.replay();
    assert.equal(loads(await inspect(none)),0);
    assert.equal(hash(rendered),hash(good));
    await none.send('disconnect');
    let keystrokes=[];
    api.window.createTerminal=({pty})=>({show() {
        pty.open();
        for (const keys of keystrokes) pty.handleInput(keys);
    }});
    keystrokes=['5\r','\n8','\x04'];
    const terminal=await setup('Ask');
    await terminal.run();
    assert.equal(hash(rendered),hash(good));
    const replayed=await terminal.replay();
    assert.equal((await inspect(replayed)).at(-1)['Stdin submitted'],'3 bytes');
    keystrokes=['5\r','\x03'];
    await terminal.run();
    assert.equal(replayed.ended(),1);
    await terminal.replay(false);
    console.log('PASS Console Run identity, malformed and late replies, frozen load vs runtime call, terminal EOF and cancel');

    // An independent differential checks the shared stdin cursor. The
    // final LF of a CRLF pair is deferred until another read. The replay
    // can count successful reads but cannot deduce this cursor from writes.
    const filePlan=path.join(dir,'Original.plan');
    await fs.writeFile(filePlan,privatePlan,{mode:0o600,flag:'wx'});
    const {spawnSync}=require('node:child_process');
    const echo=async (input,observe)=>{
        const tmp=path.join(dir,'test.in');
        const stream=await fs.open(tmp,'wx+',0o600);
        try {
            await fs.unlink(tmp);
            await stream.write(Buffer.from(input),0,Buffer.byteLength(input),0);
            const child=spawnSync(path.join(root,'give'),['run-plan',filePlan,'-'],{
                cwd:root,stdio:[stream.fd,'pipe','pipe','pipe'],timeout:30000,
                env:{...process.env,GIVE_EDITOR_ROOT:context.extensionPath,GIVE_EDITOR_RECORD:observe?'1':'0',
                    GIVE_EDITOR_RETAINED_ACTIVATIONS:observe?'1':'0'}});
            assert.ifError(child.error);
            assert.equal(child.signal,null);
            if (observe) assert(operations.decodeConsole(child.output[3].toString(),map));
            else assert.equal(child.output[3].length,0);
            return [child.status,hash(child.stdout),hash(child.stderr),hash(await stream.readFile())];
        } finally { await stream.close(); }
    };
    for (const [input,status,stdout,tail] of [
        ['5\n8\n📎',0,good,'📎'], ['5\r\n8\r\n📎',0,good,'\n📎'],['5\n8',0,good,''],
        ['5\n',1,second,''], ['5\n\n8\n',1,second,'8\n'], ['2147483638\r\n8\n',1,first,'\n8\n'],
        ['5\n2147483633\n📎',1,second,'📎'],['5\n2147483638\n📎',1,second,'📎']
    ]) {
        const plain=await echo(input,false);
        assert.deepEqual(await echo(input,true),plain);
        assert.deepEqual([plain[0],plain[1],plain[3]],[status,hash(stdout),hash(tail)]);
    }
    console.log('PASS ordinary versus observed Console process · exact stdout, stderr, status and unread UTF-8 suffix');

    // Monitor an intentionally clipped real invocation. Its ordinary
    // output is still delivered. No previous or partial replay is offered.
    const capped=await setup('Ask',false,s=>s.slice(0,s.indexOf('private const'))+
        'public int main(){var n=0; for(var i=0;i<1100;i++){n=Advance(n);} Console.WriteLine(n);return 0;}');
    await capped.run('');
    assert.equal(hash(rendered),hash('11000\n'));
    assert.equal(JSON.parse(wire.split('\n')[1]).truncated,true);
    await capped.replay(false);
    console.log('PASS bounded Console recording · program finishes, clipped history unavailable');

}

async function test() {
    const tmp=path.join(root,'tmp');
    await fs.mkdir(tmp,{recursive:true});
    const dir=await fs.mkdtemp(path.join(tmp,'console run 📎 '));
    const proc=spawn('dotnet',[path.join(context.extensionPath,'server/Monad.LanguageServer.dll')],
        {stdio:['pipe','pipe','inherit']});
    const done=once(proc,'exit');
    const lsp=rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),new rpc.StreamMessageWriter(proc.stdin));
    lsp.onNotification('textDocument/publishDiagnostics',()=>{});
    lsp.listen();
    try {
        await lsp.sendRequest('initialize',{capabilities:{}});
        await lsp.sendNotification('initialized',{});
        await exercise(lsp,dir);
    } finally {
        profiles.clearPackage();
        await lsp.sendRequest('shutdown');
        await lsp.sendNotification('exit');
        assert.equal((await done)[0],0);
        lsp.dispose();
        await fs.rm(dir,{recursive:true,force:true});
    }
}
test().catch(error=>{console.error(error.stack);process.exitCode=1;});
