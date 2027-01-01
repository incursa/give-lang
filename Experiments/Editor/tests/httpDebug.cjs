// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Actual packaged debugger and loopback listener with a small VS Code port.
// No tasks, checkout compiler or installed extension participate.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const os = require('node:os');
const {post}=require('./httpClient.cjs');
const {setTimeout:delay} = require('node:timers/promises');
const profiles = require('../client/profile');
const {register} = require('../client/httpDebug');
const {file, fixture, barrier} = require('./linkedFixture.cjs');

async function until(test,why) {
    for (let i=0;i<600;i++) {
        const answer = test();
        if (answer) return answer;
        await delay(10);
    }
    throw new Error('Waiting for '+why);
}
async function test(root) {
    const context = {extensionPath:path.resolve(__dirname,'../client'),subscriptions:[]};
    const folder = {check(){},file:async uri=>uri.fsPath,runtime:'dotnet',
        tools:path.join(context.extensionPath,'server/tools')};
    const {api,docs,creates}=fixture();
    const warnings=[],sessions=[];
    const commands=new Map();
    api.commands={registerCommand:(name,fn)=>commands.set(name,fn),executeCommand:()=>{}};
    api.StatusBarAlignment={Left:1};
    const clipboard=[];
    api.env={clipboard:{writeText:async value=>clipboard.push(value)}};
    const status={show(){this.visible=true;},hide(){this.visible=false;}};
    api.window.createStatusBarItem=()=>status;
    api.window.setStatusBarMessage=()=>{};
    api.window.showWarningMessage=message=>warnings.push(message);
    api.window.showErrorMessage=message=>warnings.push(message);
    const {lib,main}=await require('./units.cjs')();
    const manifest=JSON.stringify({schema:'give.project.v3',source:'App.gv'});
    async function add(name,text) {
        const dir=path.join(root,name);
        await fs.mkdir(dir);
        const filename=path.join(dir,'App.gv');
        await fs.writeFile(filename,'\uFEFF'+text);
        const doc={uri:file(filename),languageId:'monadsharp',version:1,getText:()=>text};
        docs.push(doc);
        return doc;
    }
    const app=await add('Consumer',main), library=await add('Library',lib);
    const project=app.uri.fsPath+'.json';
    await fs.writeFile(project,manifest);
    profiles.projects.set(app,manifest);
    api.window.activeTextEditor={document:app};
    function bind() {
        profiles.clearPackage();
        profiles.binding={id:'same',pins:[],views:new Map()};
        for (const doc of docs) profiles.members.add(doc);
    }
    bind();
    const live='give-http';
    let zero=false;
    Object.assign(api.debug,{
        registerDebugConfigurationProvider(type,resolver) { assert.equal(type,live); this.resolver=resolver; },
        registerDebugAdapterDescriptorFactory(type,factory) { assert.equal(type,live); this.factory=factory; },
        onDidTerminateDebugSession(){},
        async startDebugging(_folder,configuration) {
            const record={id:'request'+sessions.length,configuration};
            assert.equal(this.resolver.resolveDebugConfiguration(null,configuration),configuration);
            for (const fields of [{capture:'other'},{program:'/tmp/other'},{preLaunchTask:'other'},{request:'attach'}])
                assert.equal(this.resolver.resolveDebugConfiguration(null,{...configuration,...fields}),null);
            const {adapter}=this.factory.createDebugAdapterDescriptor(record);
            assert.throws(()=>this.factory.createDebugAdapterDescriptor(record));
            const messages=[];
            let seq=0;
            adapter.onDidSendMessage(m=>messages.push(m));
            const send=async (command,args={},success=true)=>{
                const id=++seq;
                adapter.handleMessage({type:'request',seq:id,command,arguments:args});
                const response=await until(()=>messages.find(m=>m.request_seq===id),command);
                assert.equal(response.success,success,command+' '+response.message);
                return response.body;
            };
            const bp=async (source,line)=> (await send('setBreakpoints',{source,
                breakpoints:line ? [{line}] : []})).breakpoints[0]?.verified;
            await send('initialize',{linesStartAt1:!zero,columnsStartAt1:!zero});
            await send('launch',configuration);
            assert(!adapter.url);
            assert.equal(await bp({path:library.uri.fsPath},11-zero),true);
            assert.equal(await bp({path:library.uri.fsPath,sourceReference:1},11-zero),false);
            assert.equal(await bp({path:app.uri.fsPath},11-zero),false);
            await send('configurationDone');
            const stops=()=>messages.filter(m=>m.event==='stopped');
            const stop=async i=>until(()=>stops()[i]?.body,'stop '+i+': '+warnings);
            sessions.push({adapter,send,stop,stops,bp,url:adapter.url,closed:()=>messages.some(m=>m.event==='terminated')});
            return true;
        }
    });
    const close=await register(api,context,folder);
    const launch=commands.get('monadsharp.debugGiveHttp');
    const start=async ()=>{
        const started=await launch();
        assert.equal(started,true,warnings.join('\n'));
        const session=sessions.at(-1);
        assert.match(session.url,/^http:\/\/127\.0\.0\.1:/);
        return session;
    };
    try {
        api.workspace.isTrusted=false;
        assert.equal(await launch(),false);
        api.workspace.isTrusted=true;
        assert.equal(sessions.length,0);
        const s=await start();
        assert.equal(await launch(),false);
        assert(status.visible);
        await commands.get(status.command)();
        assert.deepEqual(clipboard,[`curl -q --noproxy '*' -sS -i -H 'Content-Type: application/json' --data '{"input":12}' ${s.url}/run`]);
        const first=post(s.url,12);
        const a=await s.stop(0);
        assert.equal(a.reason,'breakpoint');
        const frame=async threadId=>(await s.send('stackTrace',{threadId})).stackFrames[0];
        const control=(command,threadId,success=true)=>s.send(command,{threadId},success);
        const f=await frame(a.threadId);
        assert.equal(f.source.path,library.uri.fsPath);
        assert.equal(f.line,11);
        const scopes=(await s.send('scopes',{frameId:f.id})).scopes;
        const vars=async ref=>(await s.send('variables',{variablesReference:ref})).variables;
        assert(!(await vars(scopes[0].variablesReference)).some(v=>v.value==='3048'));
        assert.equal((await post(s.url,1).reply)[0],409);
        await control('next',a.threadId);
        assert.equal((await s.stop(1)).reason,'step');
        assert.equal((await frame(a.threadId)).line,6);
        await s.send('variables',{variablesReference:scopes[0].variablesReference},false);
        await control('next',a.threadId);
        await s.stop(2);
        const g=await frame(a.threadId);
        const inputs=(await s.send('scopes',{frameId:g.id})).scopes[1];
        assert.deepEqual((await vars(inputs.variablesReference)).map(v=>v.value),['12','254']);
        assert(!first.received());
        await control('continue',a.threadId);
        assert.deepEqual(await first.reply,[200,{success:true,result:3048}]);
        const abandoned=post(s.url,1);
        const b=await s.stop(3);
        // Hold a DAP continue in a disk check across disconnect and a new stop.
        const guard=s.adapter.selection, check=guard.check, pause=barrier();
        guard.check=async()=>{guard.check=check; pause.enter(); await pause.released; return check();};
        const delayed=control('continue',b.threadId,false);
        await pause.entered;
        abandoned.req.destroy();
        await until(()=>!s.adapter.request,'disconnect');
        const last=post(s.url,8454661);
        const c=await s.stop(4);
        assert.notEqual(b.threadId,c.threadId);
        pause.release();
        await delayed;
        await control('continue',b.threadId,false);
        assert.equal(s.stops().length,5);
        await control('continue',c.threadId);
        await s.stop(5);
        assert(!last.received());
        await control('continue',c.threadId);
        assert.deepEqual(await last.reply,[422,{success:false,failure:'Overflow'}]);
        await s.bp({path:library.uri.fsPath});
        assert.deepEqual(await post(s.url,12).reply,[200,{success:true,result:3048}]);
        assert.equal(s.stops().length,6);
        // Even a helper manifest that has disappeared by the time of
        // the reread invalidates this initially manifestless selection.
        creates.fire(file(library.uri.fsPath+'.json'));
        await until(s.closed,'new project sibling');
        await assert.rejects(post(s.url,12).reply,{code:'ECONNREFUSED'});

        zero=true;
        const t=await start();
        const held=post(t.url,12);
        const d=await t.stop(0);
        const shifted=await t.send('stackTrace',{threadId:d.threadId});
        assert.equal(shifted.stackFrames[0].line,10);
        await fs.writeFile(project+'.new',manifest);
        await fs.rename(project+'.new',project);
        await t.send('next',{threadId:d.threadId},false);
        await until(t.closed,'identical replacement');
        assert([503,'ECONNRESET'].includes(await held.reply.then(v=>v[0],e=>e.code)));
        assert(!status.visible);
        await commands.get(status.command)();
        assert.equal(clipboard.length,1);
        await assert.rejects(post(t.url,12).reply,{code:'ECONNREFUSED'});
        console.log('PASS live command, multiple requests, held Step, stale Continue, ownership, same names, BOM, rebind guards');
    } finally {
        await close();
        profiles.clearPackage();
    }
}

(async()=>{
    const dir=await fs.realpath(await fs.mkdtemp(path.join(os.tmpdir(),'Give HTTP test ')));
    try { await test(dir); }
    finally { await fs.rm(dir,{recursive:true}); }
})().catch(e=>{console.error(e);process.exitCode=1;});
