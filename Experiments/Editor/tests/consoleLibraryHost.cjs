// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {execFile} = require('node:child_process');
const {promisify} = require('node:util');
const {createHash} = require('node:crypto');

// The installed client, LSP and runner use the disposable checkout. Compile
// expectations directly and independently with the matching CLI tool.
module.exports = async function consoleLibraryHost(api,until,root,extension) {
    const box = process.env.GIVE_BOX;
    const dir = await fs.mkdtemp(path.join(root,'tmp/Console library '));
    const sample = path.resolve(__dirname,'../../../examples/learn/ConsoleLibrary');
    const cmd = (name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const compile = async (...args)=>(await promisify(execFile)(process.env.REAL_DOTNET,
        [path.join(extension,'server/tools/Monad.Library.dll'),...args],{encoding:'buffer'})).stdout;
    const digest = bytes=>createHash('sha256').update(bytes).digest('hex');
    const read = file=>fs.readFile(path.join(box,file),'utf8');
    const output = re=>api.workspace.textDocuments.some(d=>d.uri.scheme==='output' && re.test(d.getText()));
    const docs = [];
    const replay = require('./linkedSession.cjs')(api,until);
    const {show} = replay;
    const open = async name=>{
        const file=path.join(dir,name+'.gv');
        for (const suffix of ['','.json']) await fs.copyFile(path.join(sample,name+'.gv')+suffix,file+suffix);
        const doc=await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
        assert.equal(doc.languageId,'monadsharp');
        return doc;
    };
    const pack = async (doc,name)=>{
        const bytes = await compile('pack','Lesson.Steps',doc.fileName);
        const uri = api.Uri.file(path.join(box,name+'.json'));
        await fs.writeFile(uri.fsPath,bytes,{flag:'wx'});
        return {uri,sha256:createHash('sha256').update(bytes).digest('hex')};
    };
    const flag = path.join(box,'observe-console');
    let pending, terminal;
    const watch = api.window.onDidOpenTerminal(t=>{if (t.name==='Give · Ask.gv') terminal=t;});
    try {
        const steps=await open('Steps'), greeting=await open('Show'), report=await open('Report'), ask=await open('Ask');
        const initial=await pack(steps,'steps-initial');
        assert.equal(initial.sha256,'ad78290d971bb893b28cb2daf6d0c2147b4955560d5715469fc7ed641c65937a');
        const bind = async (doc,pin)=>{
            await show(doc);
            const reply=await cmd('bindGiveLibrary',{sources:pin ? [doc.uri] : [steps.uri,doc.uri],
                modules:pin ? [pin] : [],recordEntries:[]});
            assert.equal(reply?.valid,true,doc.fileName);
            assert.equal(reply.consoleCaller,doc.uri.toString());
            await until('checked Console caller',()=>!api.languages.getDiagnostics(doc.uri)
                .some(d=>d.severity===api.DiagnosticSeverity.Error));
            return compile('console-plan',...pin ? ['--module',pin.uri.fsPath,pin.sha256] :
                ['--source',steps.fileName],doc.fileName);
        };
        await fs.writeFile(flag,'on',{flag:'wx'});
        let calls=await read('calls');
        async function complete(plan,status) {
            assert.equal(await read('actual-plan'),digest(plan),'CLI and Run Give plans');
            const receipt=JSON.parse(await read('console-exit'));
            assert.equal(receipt.status,status);
            await assert.rejects(fs.stat(receipt.path),{code:'ENOENT'});
            calls+='run\n';
            assert.equal(await read('calls'),calls);
        }
        async function run(doc,input,plan,want,status=0) {
            await show(doc);
            const result=await cmd('runGive',input===undefined ? doc.uri : {input});
            assert(status===1 ? result===undefined : result===want,'unexpected returned stdout');
            assert.equal(await read('console-out'),digest(want));
            await complete(plan,status);
        }
        const hello=n=>'Starting program...\nHello!\nValue of x: 5\nNew value of x: '+n+'\n';
        const replace = async (from,to)=>{
            // Edit the sibling while keeping the caller selected.
            const editor=await api.window.showTextDocument(steps,
                {viewColumn:api.ViewColumn.Two,preview:false,preserveFocus:true});
            const i=steps.getText().indexOf(from);
            assert(i>=0);
            assert(await editor.edit(e=>e.replace(new api.Range(steps.positionAt(i),steps.positionAt(i+from.length)),to)));
        };
        const sourcePlan=await bind(greeting);
        await run(greeting,undefined,sourcePlan,hello(15));
        assert.equal(await cmd('runGivePackage',{input:'[]'}),undefined);
        const observed=await replay.last(greeting);
        await observed.step('continue');
        assert.equal((await observed.info()).Value,'0');
        await replay.finish(observed);
        assert.equal(await cmd('runGive',steps.uri),undefined);
        assert.equal(await read('calls'),calls);
        const pinnedPlan=await bind(greeting,initial);
        assert.deepEqual(pinnedPlan,sourcePlan);
        await run(greeting,undefined,pinnedPlan,hello(15));
        for (const pin of [undefined,initial]) {
            const plan=await bind(report,pin);
            await run(report,'2147483647',plan,'Value of x: 2147483647\nSkipped\n',7);
            await until('Console exit 7',()=>output(/Process exited with status 7/));
            const skipped=await replay.last(report);
            await skipped.step('continue');
            const status=await skipped.info();
            assert.equal(status.Value,'7');
            assert(!status.Outcome);
            await replay.finish(skipped);
            await run(report,'2147483638',plan,'Value of x: 2147483638\n',1);
            await until('Console output before overflow',()=>output(/Value of x: 2147483638\r?\nReport\.gv · Give exited with status 1/));
        }

        // The compiler must see both initializers without even opening
        // a terminal. Only a separate Run may consume input or write.
        const evaluate = async pin=>{
            const plan=await bind(ask,pin);
            const library=pin ? await replay.view(pin,steps.getText()) : steps;
            const before=await read('console-out');
            const s=await replay.capture(ask);
            const frozen=[];
            for (let i=1;i<=10;i++) {
                if (i>1) await s.step('next');
                const info=await s.info();
                assert.equal(info.Event,i+'/10');
                assert.equal(info.Stage,'Compiler evaluation');
                assert.equal(info.Input,undefined);
                if (info.Origin==='frozen result') {
                    const file=info.Initializer==='Increment' ? library : ask;
                    const frame=await s.frame();
                    assert.equal(frame.source.path,file.uri.scheme==='file' ? file.fileName : file.uri.toString());
                    frozen.push([info.Initializer,info.Value,frame.line]);
                }
            }
            assert.deepEqual(frozen,[['Increment','10',8],['Seed','5',5]]);
            await replay.finish(s);
            calls+='plan\n';
            assert.equal(await read('calls'),calls);
            assert.equal(await read('console-out'),before);
            assert.equal(terminal,undefined);
            return plan;
        };
        const inspectRun=async(pin,fault)=>{
            const library=pin ? await replay.view(pin,steps.getText()) : steps;
            const where=pin ? library.uri.toString() : steps.fileName;
            const s=await replay.last(ask);
            assert.equal(s.session.configuration.name,'Give last run');
            for (const key of ['input','output','events','trace'])
                assert(!Object.hasOwn(s.session.configuration,key));
            assert(!await s.verified(ask.fileName,5)); // Seed initializer
            assert(!await s.verified(where,8)); // Increment initializer
            assert(await s.verified(where,12,12)); // Advance's Add
            for (let i=0;i<(fault==='first'?1:2);i++) {
                const stop=await s.step('continue');
                const info=await s.info();
                const {stackFrames:frames}=await s.ask('stackTrace');
                assert.equal(frames.length,2);
                assert.equal(frames[0].source.path,where);
                assert.deepEqual([frames[0].line,frames[0].column],[12,12]);
                assert.equal(frames[1].source.path,ask.fileName);
                assert.equal(frames[1].line,i ? 14 : 11);
                assert.equal(info['Caller slot'],i ? '15' : '6');
                const failed=fault==='first' || (i && fault==='library');
                assert.equal(info.Phase,failed?'fault':'settled');
                assert.equal(stop.reason,failed?'exception':'breakpoint');
                assert.equal(info.Input,undefined);
                assert(!JSON.stringify([info,stop,frames]).match(/214748363[38]|First: |Result: |Second: |Total: /));
            }
            if (fault==='caller') {
                assert.equal((await s.step('continue')).reason,'exception');
                const top=await s.frame();
                assert.equal(top.source.path,ask.fileName);
                assert.equal(top.line,14);
                assert.match((await s.info()).Operation,/Learn\.main #17 Add$/);
            }
            if (!fault) {
                await s.step('reverseContinue');
                assert.equal((await s.info())['Caller slot'],'6');
                await s.step('continue');
            }
            await s.step('continue');
            const last=await s.info();
            assert.equal(last.Value,fault?'1':'0');
            assert.equal(!!last.Outcome,!!fault);
            await replay.finish(s);
            assert.equal(await read('calls'),calls,'offline navigation launched a tool');
        };
        const first='First: ', second='First: Result: 15\nSecond: ';
        for (const pin of [initial,undefined]) {
            const pair=await evaluate(pin);
            await run(ask,'2147483638\n8\n',pair,first,1);
            await inspectRun(pin,'first');
            await run(ask,'5\n2147483633\n',pair,second,1);
            await inspectRun(pin,'caller');
            await run(ask,'5\n2147483638\n',pair,second,1);
            await inspectRun(pin,'library');
            await run(ask,'5\r\n8\r\n',pair,second+'Total: 23\n');
            await inspectRun(pin);
            await run(ask,'-10\r\n-15\r\n',pair,first+'Result: 0\nSecond: Total: 0\n');
            await inspectRun(pin);
        }
        const plan=await bind(ask);
        // This replay must come from the interactive Run just completed.
        // No supplied input or second launch is allowed.
        await fs.writeFile(path.join(box,'console-out'),'');
        pending=cmd('runGive',ask.uri);
        await until('interactive first prompt',async()=>terminal && await read('console-out')===digest(first));
        terminal.sendText('5');
        await until('interactive second prompt',async()=>await read('console-out')===digest(second));
        terminal.sendText('8');
        assert(await pending===second+'Total: 23\n','interactive result');
        pending=undefined;
        await complete(plan,0);
        await until('interactive terminal closed',()=>!api.window.terminals.includes(terminal));
        terminal=undefined;
        await inspectRun();
        assert.equal(terminal,undefined);
        await show(ask);
        await fs.writeFile(path.join(box,'console-out'),'');
        pending=cmd('runGive',ask.uri);
        await until('first prompt before input',async()=>terminal && await read('console-out')===digest(first));
        terminal.sendText('5');
        await until('second prompt before input',async()=>await read('console-out')===digest(second));
        // A private change after admission must not replace the running
        // plan. The next launch must not read the dirty buffer.
        await replace('Twice(5)','Twice(6)');
        terminal.sendText('8');
        assert(await pending===second+'Total: 23\n','actual terminal result changed after edit');
        pending=undefined;
        await complete(plan,0);
        await until('Give terminal closed',()=>!api.window.terminals.includes(terminal));
        await show(ask);
        assert.equal(await cmd('replayGiveRun',ask.uri),undefined);
        assert.equal(await cmd('runGive',{input:'5\n8\n'}),undefined);
        assert.equal(await read('calls'),calls);
        assert(await steps.save());
        const edited=await pack(steps,'steps-edited');
        assert.notEqual(edited.sha256,initial.sha256);
        // The same binding tracks valid saved library edits.
        await run(ask,'5\n8\n',await compile('console-plan','--source',steps.fileName,ask.fileName),
            'First: Result: 17\nSecond: Total: 27\n');
        await run(greeting,undefined,await bind(greeting),hello(17));
        await run(greeting,undefined,await bind(greeting,initial),hello(15));
        await run(greeting,undefined,await bind(greeting,edited),hello(17));
        await fs.copyFile(initial.uri.fsPath,edited.uri.fsPath);
        assert.equal(await cmd('runGive',greeting.uri),undefined);
        assert.equal(await read('calls'),calls);
        console.log('PASS bound Console · checked plans, original interactive and supplied input replays, both overflow sites, exit 7 and stale edits');
    } finally {
        watch.dispose();
        await replay.dispose();
        terminal?.dispose();
        if (pending) await pending;
        await fs.rm(flag,{force:true});
        await cmd('detachGivePackage');
        for (const doc of docs) if (!doc.isClosed) {
            await show(doc);
            await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
