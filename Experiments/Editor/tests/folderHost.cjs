// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Only files inside this disposable profile and its initially empty workspace.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const hash = data => require('node:crypto').createHash('sha256').update(data).digest('hex');
const linked = require('./linkedSession.cjs');

async function until(name, test) {
    for (let i=0; i<180; i++) {
        const answer = await test();
        if (answer) return answer;
        await new Promise(resolve=>setTimeout(resolve,80));
    }
    throw new Error('Waiting for '+name);
}

exports.run = async () => {
    const api = require('vscode'), box=path.dirname(__dirname);
    const root=api.workspace.workspaceFolders[0].uri.fsPath;
    assert.equal(root,path.join(box,'Empty room 📐'));
    assert.deepEqual(fs.readdirSync(root),[]);
    const record = line=>fs.appendFileSync(path.join(box,'events'),line+'\n');
    const [library,caller,cases]=JSON.parse(fs.readFileSync(path.join(box,'lesson.json')));
    const uri=name=>api.Uri.file(path.join(root,name));
    const command=(name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const trusted=fs.existsSync(path.join(box,'trusted'));
    assert.equal(api.workspace.isTrusted,trusted);
    const extension=api.extensions.getExtension('incursa.monadsharp-research');
    if (extension) {
        assert(extension.extensionPath.startsWith(path.join(box,'extensions')+path.sep));
        await extension.activate();
    }
    if (!trusted) {
        const registered=await api.commands.getCommands(true);
        assert(!registered.includes('monadsharp.replayGiveLinked') || !extension?.isActive ||
            !await command('replayGiveLinked',{input:'12'}));
        assert(!registered.includes('monadsharp.testGiveBound') || !extension?.isActive ||
            !await command('testGiveBound'));
        assert(!registered.includes('monadsharp.testGiveComponent') || !extension?.isActive ||
            !await command('testGiveComponent'));
        assert(!registered.includes('monadsharp.runGiveInput') || !extension?.isActive ||
            !await command('runGiveInput','7'));
        assert(!registered.includes('monadsharp.replayGiveRun') || !extension?.isActive ||
            !await command('replayGiveRun'));
        assert(!registered.includes('monadsharp.debugGiveHttp') || !extension?.isActive ||
            !await command('debugGiveHttp'));
        assert.deepEqual(fs.readdirSync(root),[]);
        record('PASS Restricted Mode, no workspace changes or launch');
        return;
    }
    assert(extension?.isActive);
    const {show,selected,toggle,capture,sessions,finish,dispose}=linked(api,until);
    const tasks=[];
    const started=api.tasks.onDidStartTask(e=>tasks.push(e.execution.task.name));
    async function create(name,content) {
        const draft=await api.workspace.openTextDocument({language:'monadsharp',content});
        await show(draft);
        const destination=uri(name);
        if (name==='Length.gv') {
            const escape=api.Uri.file(path.join(box,'Elsewhere.gv'));
            assert.equal(await command('createProject',{destination:escape}),undefined);
            assert(!fs.existsSync(escape.fsPath) && !fs.existsSync(escape.fsPath+'.json'));
        }
        assert.equal(await command('createProject',{destination}),true);
        const doc=api.window.activeTextEditor.document;
        assert.equal(doc.uri.toString(),destination.toString());
        assert.equal(doc.getText(),content);
        assert.deepEqual(JSON.parse(fs.readFileSync(doc.fileName+'.json')),
            {schema:'give.project.v3',source:path.basename(doc.fileName)});
        return doc;
    }
    async function bind(lib,app) {
        await show(app);
        const reply=await command('bindGiveLibrary',{sources:[app.uri,lib.uri]});
        assert.equal(reply?.valid,true);
    }
    let tested;
    async function predictions(app) {
        const file=app.fileName+'.tests.json';
        const launches=[];
        const observe=api.debug.onDidStartDebugSession(d=>launches.push(d.type));
        try {
            assert.equal(await command('testGiveBound'),false);
            assert(!fs.existsSync(file));
            const wrong=JSON.parse(cases);
            wrong.cases[4].failure='Bounds';
            fs.writeFileSync(file,JSON.stringify(wrong));
            const failure=await command('testGiveBound');
            assert.deepEqual(failure.mismatch,
                {index:5,input:8454661,mode:'checked',expected:'Bounds',actual:'Overflow'});
            fs.writeFileSync(file,cases);
            const tests=await api.workspace.openTextDocument(api.Uri.file(file));
            const view=await show(tests);
            assert(await view.edit(e=>e.insert(new api.Position(0,0),' ')));
            await show(app);
            assert(tests.isDirty);
            assert.equal(await command('testGiveBound'),false);
            assert.equal(fs.readFileSync(file,'utf8'),cases);
            await show(tests);
            await api.commands.executeCommand('workbench.action.files.revert');
            assert(!tests.isDirty);
            await show(app);
            tested=await command('testGiveBound');
            assert.deepEqual([tested.entry,tested.count,tested.mismatch],['Bench.main',6,null]);
            assert.deepEqual(launches,[]);
            record('Missing and dirty predictions refused, case 5 Bounds vs Overflow, then all six passed '+tested.planSha256);
        } finally { observe.dispose(); }
    }
    const captures=[];
    async function replay(lib,app,n) {
        const s=await capture(app,n);
        assert.equal((await s.frame()).source.path,app.fileName);
        await until('library breakpoint',()=>s.requests.some(r=>
            r.arguments.source.path===lib.fileName && r.arguments.breakpoints.some(b=>b.line===11) &&
            s.replies.some(answer=>answer.request_seq===r.seq && answer.body.breakpoints.some(b=>b.verified))));
        // A line breakpoint also catches the field projection before Mul.
        assert.equal((await s.step('continue')).reason,'breakpoint');
        const field=await s.frame(),first=await s.info();
        assert.deepEqual([field.source.path,field.line,field.column,field.endColumn],
            [lib.fileName,11,12,27]);
        assert.deepEqual([first.Operation,first.Value],['main #6 Copy',String(n)]);
        await until('length field selected',()=>selected(lib,'distance.amount'));
        const reason=(await s.step('continue')).reason;
        const failure=n===8454661;
        assert.equal(reason,failure?'exception':'breakpoint');
        const frame=await s.frame(),info=await s.info();
        assert.deepEqual([frame.source.path,frame.line,frame.column,frame.endColumn],[lib.fileName,11,12,43]);
        assert.equal(info.Input,String(n));
        assert.equal(info.Operation,'main #8 Mul');
        assert.equal(info.Value,failure?'Overflow':'3048');
        if (failure) assert(!('Result' in info));
        else assert.equal(info.Result,'3048');
        const plan=info['Plan SHA-256'];
        assert.equal(info['Caller SHA-256'],hash(caller));
        assert.equal(info['Library SHA-256'],hash(library));
        assert.match(plan,/^[a-f0-9]{64}$/);
        const highlighted=()=>selected(lib,'distance.amount * TenthsPerInch');
        // Code can collapse the selection to the start on an exception.
        // Verify the actual cursor, then show both full recorded ranges.
        await until('operation or exception caret',()=>{
            const editor=api.window.activeTextEditor;
            return highlighted() || (failure && editor?.document===lib && editor.selection.isEmpty &&
                editor.selection.start.isEqual(new api.Position(10,11)));
        });
        record('opened '+(highlighted()?'full range':'exception caret'));
        await command('showGiveReplaySite');
        await until('call selected',()=>selected(app,'ToTenths(Inches(n))'));
        await command('showGiveReplaySite');
        await until('operation selected',highlighted);
        assert.equal((await s.info()).Event,info.Event);
        await s.step('stepBack');
        const before=await s.info();
        assert.notEqual(before.Event,info.Event);
        assert.deepEqual([before.Operation,before.Value],['main #7 Const','254']);
        assert.equal((await s.step('continue')).reason,reason);
        assert.equal((await s.info()).Event,info.Event);
        record([n,reason,info.Value,frame.source.path,plan].join(' '));
        captures.push({n,plan,value:info.Value});
        return s;
    }
    try {
        if (fs.existsSync(path.join(box,'inventory.json'))) {
            await require('./inventoryHost.cjs')(api,{root,box,show,command,create,until,record,tasks,
                capture,toggle,selected,finish});
            return;
        }
        const lib=await create('Length.gv',library), app=await create('Bench.gv',caller);
        record('created two projects');
        // Even the presence of checkout markers must not enable a fallback.
        const nested=path.join(root,'Experiments/Editor/client');
        fs.mkdirSync(nested,{recursive:true});
        fs.mkdirSync(path.join(root,'Compiler'));
        fs.writeFileSync(path.join(nested,'package.json'),JSON.stringify({name:'monadsharp-research',publisher:'incursa'}));
        for (const mark of ['Monad.csproj','Compiler/Monad.Compiler.csproj']) fs.writeFileSync(path.join(root,mark),'');
        for (const name of ['give','dotnet']) fs.writeFileSync(path.join(root,name),
            '#!/bin/sh\ntouch invoked\nexit 99\n',{mode:0o700});
        await bind(lib,app);
        if (!fs.existsSync(path.join(box,'closing-test'))) await predictions(app);
        await toggle(lib,11,true);
        await require('./liveHttpHost.cjs')(api,{app,lib,box,record,show,selected,command,until,bind});
        assert.deepEqual(tasks,[]);
        assert(!fs.existsSync(path.join(root,'invoked')));
        if (fs.existsSync(path.join(box,'live-only'))) {
            await toggle(lib,11,false);
            record('PASS live HTTP debugger, no tasks or workspace commands '+JSON.stringify(linked.breakpointChecks));
            return;
        }
        await bind(lib,app);
        await finish(await replay(lib,app,12));
        const second=await replay(lib,app,8454661);
        const manifest=app.fileName+'.json';
        fs.writeFileSync(manifest+'.new',fs.readFileSync(manifest));
        fs.renameSync(manifest+'.new',manifest);
        await until('retire on identical manifest replacement',()=>second.ended);
        await toggle(lib,11,false);

        for (const name of ['Call','Scale']) fs.mkdirSync(path.join(root,name));
        const otherLib=await create('Scale/Main.gv',library);
        const otherApp=await create('Call/Main.gv',caller);
        await bind(otherLib,otherApp);
        await toggle(otherLib,11,true);
        const third=await replay(otherLib,otherApp,12);
        const view=await show(otherLib);
        assert(await view.edit(e=>e.insert(new api.Position(10,0),'\n')));
        assert(await otherLib.save());
        await until('retire on source edit',()=>third.ended);
        await until('breakpoint followed the saved edit',()=>api.debug.breakpoints.some(bp=>
            bp.location?.uri.toString()===otherLib.uri.toString() && bp.location.range.start.line===11));
        await toggle(otherLib,12,false);
        assert.equal(sessions.length,3);
        assert(captures.every(c=>tested.planSha256===c.plan));
        assert.deepEqual(tasks,[]);
        assert(!fs.existsSync(path.join(root,'invoked')));
        for (const name of ['give','dotnet']) fs.unlinkSync(path.join(root,name));
        fs.writeFileSync(path.join(box,'captures.json'),JSON.stringify(captures));
        record('PASS folder replay, exact selections, reverse, retirement, no tasks, breakpoints '+
            JSON.stringify(linked.breakpointChecks));
    } finally {
        started.dispose();
        await dispose();
    }
};
