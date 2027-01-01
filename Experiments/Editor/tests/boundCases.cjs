// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// The installed code, compiler and case engine run here. The editor port
// lets a completed reply wait while a selection, buffer or file changes.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const os = require('node:os');
const {execFileSync} = require('node:child_process');
const {fixture,compile,file,barrier} = require('./linkedFixture.cjs');
const {hash} = require('../client/linkedLocations');
const profiles = require('../client/profile');
const {register} = require('../client/boundCases');
const runner = require('../client/giveRunner');
const launch = runner.launch;

async function check(root) {
    await require('./inputHistory.cjs')();
    const context={extensionPath:path.join(__dirname,'../client'),subscriptions:[]};
    const tools=path.join(context.extensionPath,'server/tools');
    await require('./inputOrigins.cjs')({root,tools});
    const folder={check(){},file:async uri=>uri.fsPath,runtime:'dotnet',tools};
    const {api,docs,edits,creates,disk,sessions,start,begin}=fixture();
    const {lib,main,suite}=await require('./units.cjs')();
    const manifest=JSON.stringify({schema:'give.project.v3',source:'Main.gv'});
    async function add(dir,text) {
        await fs.mkdir(path.join(root,dir));
        const uri=file(path.join(root,dir,'Main.gv'));
        const doc={uri,version:1,languageId:'monadsharp',text,getText:()=>doc.text};
        docs.push(doc);
        await fs.writeFile(uri.fsPath,'\uFEFF'+text);
        return doc;
    }
    const app=await add('My App',main), library=await add('📐 Units',lib);
    const source=app.uri.fsPath, helper=library.uri.fsPath, cases=source+'.tests.json';
    await fs.writeFile(source+'.json',manifest);
    profiles.projects.set(app,manifest);
    function bind() {
        profiles.clearPackage();
        profiles.binding={id:'bound',pins:[],views:new Map()};
        profiles.members.add(app);
        profiles.members.add(library);
        api.window.activeTextEditor={document:app};
    }
    async function update(doc,text) {
        doc.text=text;
        doc.version++;
        await fs.writeFile(doc.uri.fsPath,'\uFEFF'+text);
        bind();
    }
    bind();
    const lines=[],alerts=[];
    let invoke,run,component,gate,mutate,before,cancel,launches=0;
    api.commands={registerCommand:(name,fn)=>{
        if (name==='monadsharp.runGiveInput') run=fn;
        else if (name==='monadsharp.testGiveComponent') component=fn;
        else { assert.equal(name,'monadsharp.testGiveBound'); invoke=fn; }
    }};
    api.CancellationTokenSource=class {
        listeners=new api.EventEmitter();
        token={isCancellationRequested:false,onCancellationRequested:this.listeners.event};
        cancel() { this.token.isCancellationRequested=true; this.listeners.fire(); }
        dispose() { this.listeners.dispose(); }
    };
    api.window.withProgress=async (options,fn)=>{
        assert(options.cancellable);
        const user=new api.CancellationTokenSource();
        cancel=()=>user.cancel();
        await before?.();
        return fn({},user.token);
    };
    for (const type of ['Error','Warning','Information'])
        api.window['show'+type+'Message']=text=>alerts.push([type,text]);
    register(api,context,folder,{appendLine:line=>lines.push(line)});
    runner.launch=async (request,token)=>{
        assert.deepEqual(request,{folder,cwd:tools,source,librarySource:helper,folderTest:true});
        ++launches;
        const reply=await launch(request,token);
        if (gate) {
            gate.enter(token);
            await gate.released;
        }
        if (mutate) {
            const body=JSON.parse(reply.result);
            mutate(body);
            reply.result=JSON.stringify(body);
        }
        return reply;
    };
    async function reject(reason) {
        const n=lines.length;
        assert.equal(await invoke(),false);
        assert.equal(lines.length,n+1);
        assert.match(lines.at(-1),reason);
    }
    await reject(/Main\.gv\.tests\.json.*give\.tests\.v1/);
    await assert.rejects(fs.stat(cases),{code:'ENOENT'});
    await fs.writeFile(cases,suite);
    api.workspace.isTrusted=false;
    await reject(/changed|trusted/);
    api.workspace.isTrusted=true;
    docs.push({uri:file(cases),isDirty:true,getText:()=>suite});
    await reject(/Save Main\.gv\.tests\.json/);
    docs.pop();
    app.isDirty=true;
    await reject(/changed/);
    app.isDirty=false;
    profiles.binding.pins.push({uri:file(helper),sha256:hash(lib)});
    await reject(/Bind/);
    bind();
    await fs.rename(cases,cases+'.moved');
    await fs.symlink(cases+'.moved',cases);
    await reject(/regular/);
    await fs.unlink(cases);
    await fs.rename(cases+'.moved',cases);
    before=()=>cancel();
    await reject(/canceled/);
    before=null;
    const installed=context.extensionPath;
    context.extensionPath=root;
    await reject(/unavailable/);
    context.extensionPath=installed;
    assert.equal(launches,0);
    const pass=await invoke({source:'/ignored',table:'ignored'});
    assert.deepEqual([pass.entry,pass.count,pass.mismatch],['Bench.main',6,null]);
    assert.equal(alerts.at(-1)[0],'Information');
    assert.match(lines.at(-1),/6 cases, checked and prepared/);
    assert.equal(launches,1);
    await fs.writeFile(helper+'.json',manifest);
    profiles.projects.set(library,manifest);
    bind();
    assert.deepEqual(await invoke(),pass);
    const module=compile('pack','Length',helper), pin=hash(module);
    const saved=path.join(root,'sealed.json');
    await fs.writeFile(saved,module);
    assert.equal(hash(compile('link',saved,pin,source)),pass.planSha256);
    const cli=()=>execFileSync('dotnet',[path.join(tools,'GiveLocalRequests.dll'),'--package','test',
        '--entry','Bench.main','--module',saved,pin,source],{encoding:'utf8',stdio:'pipe'});
    assert.match(cli(),/PASS Bench\.main · 6 cases, checked and prepared/);
    const wrong=JSON.parse(suite);
    wrong.cases[4].failure='Bounds';
    await fs.writeFile(cases,JSON.stringify(wrong));
    assert.deepEqual((await invoke()).mismatch,
        {index:5,input:8454661,mode:'checked',expected:'Bounds',actual:'Overflow'});
    assert.match(lines.at(-1),/Case 5 of 6 \(checked\), input 8454661.*Expected Bounds, got Overflow/);
    assert.throws(cli,/Case 5 \(checked\) failed. Expected Bounds, got Overflow/);
    const repeat={input:'12',value:'3048'};
    const write=rows=>fs.writeFile(cases,JSON.stringify({schema:'give.tests.v1',cases:rows}));
    await write([repeat,repeat,{...repeat,value:'3049'}]);
    assert.equal((await invoke()).mismatch.index,3);
    await write(Array(256).fill(repeat));
    assert.equal((await invoke()).count,256);
    for (const rows of [[],Array(257).fill(repeat),[{...repeat,failure:'Contract'}],
        [{input:'01',value:'0'}],[{input:'0',failure:'Typo'}]]) {
        await write(rows);
        await reject(/Malformed Main\.gv\.tests\.json/);
    }
    for (const bytes of ['', '{', suite.replace('"input":"12"','"input":"1","input":"12"')]) {
        await fs.writeFile(cases,bytes);
        await reject(/Malformed/);
    }
    await fs.writeFile(cases,suite);
    await update(library,lib.replace('254','250'));
    assert.deepEqual((await invoke()).mismatch,
        {index:1,input:12,mode:'checked',expected:'3048',actual:'3000'});
    await update(library,lib.replace('namespace Length;','namespace Length;\nread int Price(int id);'));
    await reject(/pure scoped module/);
    await update(library,lib);
    await update(app,main.replace('import Length;','import Length;\nread int Price(int id);'));
    await reject(/pure|hook|main/);
    await update(app,main);
    await fs.unlink(helper+'.json');
    profiles.projects.delete(library);
    bind();

    for (const action of [
        async ()=>{ await fs.writeFile(cases,suite+' '); },
        async ()=>{ await fs.writeFile(cases+'.new',suite); await fs.rename(cases+'.new',cases); },
        async ()=>{ edits.fire({document:{uri:file(cases)},contentChanges:[{}]}); },
        async ()=>{ disk.fire(file(cases)); },
        async ()=>{ creates.fire(file(helper+'.json')); },
        async ()=>{ bind(); },
        async ()=>{ app.version++; }
    ]) {
        gate=barrier();
        const pending=invoke();
        const token=await gate.entered;
        assert.equal(await invoke(),false);
        await action();
        gate.release();
        assert.equal(await pending,false);
        assert.match(lines.at(-1),/changed/);
        assert(token.isCancellationRequested);
        await fs.writeFile(cases,suite);
        bind();
        gate=null;
    }
    gate=barrier();
    const pending=invoke();
    const token=await gate.entered;
    cancel();
    assert(token.isCancellationRequested);
    gate.release();
    assert.equal(await pending,false);
    assert.match(lines.at(-1),/canceled/);
    gate=null;
    for (mutate of [r=>{r.testsSha256=hash('other');}, r=>{r.count=1;}, r=>{delete r.mismatch;},
        r=>{r.mismatch={index:1,input:13,mode:'checked',expected:'3048',actual:'3000'};}])
        await reject(/case report/);
    mutate=null;
    const bundled=runner.launch;
    runner.launch=async ()=>{ throw new Error('Request attempted call 65537, exceeding --call-limit 65536.'); };
    await write([{input:'12',failure:'InvalidValue'}]);
    await reject(/exceeding --call-limit/);
    runner.launch=bundled;
    await fs.writeFile(cases,suite);
    assert.deepEqual(await invoke(),pass);
    assert.equal(await fs.readFile(cases,'utf8'),suite);
    assert.equal(sessions.length,0);
    assert.equal(profiles.binding.retire.size,0);
    console.log('PASS saved folder cases, CLI parity, pure admission, edits, cancellation, reply and index checks');
    await require('./componentCases.cjs')({app,library,source,helper,cases,api,bind,component,
        update,lines,launch,folder,tools,sessions});
    await require('./sourceCases.cjs')({root,tools,folder,api,docs,invoke,reject,launch,run,lines,cancel:()=>cancel(),
        prepare:action=>{before=action;},sessions,start,begin});
}

(async()=>{
    const root=await fs.mkdtemp(path.join(os.tmpdir(),'give-cases-'));
    const guard=setTimeout(()=>{ throw new Error('Timed out waiting for the case runner.'); },60000);
    try { await check(await fs.realpath(root)); }
    finally {
        clearTimeout(guard);
        runner.launch=launch;
        profiles.clearPackage();
        await fs.rm(root,{recursive:true,force:true});
    }
})().catch(error=>{console.error(error);process.exitCode=1;});
