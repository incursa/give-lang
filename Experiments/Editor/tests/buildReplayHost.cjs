// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

const squares = require('node:fs').readFileSync(path.join(__dirname,'../examples/Squares.gv'),'utf8');

// Real extension host, language client, checkout launcher and inline DAP.
// All fixtures, breakpoints and debug sessions belong to this test.
module.exports = async function buildReplayHost(api, until, root = path.resolve(__dirname,'../../..')) {
    const extension = api.extensions.getExtension('incursa.monadsharp-research');
    await extension.activate();
    // Observe the saved-project transition through VS Code. The test driver
    // and an installed extension can have separate module caches.
    const attached = async doc => !(await api.commands.executeCommand('vscode.executeCodeLensProvider',doc.uri))
        .some(lens=>lens.command?.command==='monadsharp.createProject');
    const dir = await fs.mkdtemp(path.join(root,'tmp/build-replay-host.'));
    const documents = new Set();
    const show = doc=>api.window.showTextDocument(doc,{preview:false,viewColumn:api.ViewColumn.One});
    const command = (name,...args)=>api.commands.executeCommand(name,...args);
    async function project(name,text) {
        const file = path.join(dir,name+'.gv');
        await fs.writeFile(file,text);
        await fs.writeFile(file+'.json',`{"schema": "give.project.v3", "source": "${name}.gv"}\n`);
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        documents.add(doc);
        await show(doc);
        assert.equal(doc.languageId,'monadsharp');
        await until(()=>attached(doc));
        return doc;
    }

    async function replay(doc,mode) {
        const runtime = mode === 'runtime';
        const bad = mode === 'overflow';
        await show(doc);
        const stops = [];
        let session, ended = false;
        const tracker = api.debug.registerDebugAdapterTrackerFactory('give-replay',{
            createDebugAdapterTracker(s) {
                session = s;
                return {onDidSendMessage(m) { if (m.event === 'stopped') stops.push(m.body); }};
            }
        });
        const end = api.debug.onDidTerminateDebugSession(s=>{ if (session?.id === s.id) ended = true; });
        const bp = new api.SourceBreakpoint(new api.Location(doc.uri,new api.Position(4,0)));
        api.debug.addBreakpoints([bp]);
        try {
            const started = runtime ? await command('monadsharp.replayGive',{input:'4'}) :
                await command('monadsharp.replayGiveBuild',doc.uri);
            assert(started,'Could not launch '+mode);
            await until(()=>stops.length > 0);
            const thread = {threadId:1};
            const stack = async ()=>(await session.customRequest('stackTrace',thread)).stackFrames[0];
            const info = async ()=>{
                const {scopes} = await session.customRequest('scopes',{frameId:1});
                const {variables} = await session.customRequest('variables',{variablesReference:scopes[0].variablesReference});
                return Object.fromEntries(variables.map(v=>[v.name,v.value]));
            };
            const move = async verb=>{
                const count = stops.length;
                await session.customRequest(verb,thread);
                await until(()=>stops.length > count);
                return stops.at(-1);
            };
            if (runtime) {
                assert.equal((await info()).Storage,'Plan constant');
                assert.equal((await info()).Value,'25');
            }
            assert.equal((await move('continue')).reason,bad?'exception':'breakpoint');
            const mul = await stack();
            assert.deepEqual([mul.line,mul.column],[5,12]);
            assert.equal(await fs.realpath(mul.source.path),doc.fileName);
            const at = await info();
            assert.equal(at.Value,runtime?'16':bad?'Overflow':'25');
            if (!runtime) {
                assert.equal(at.Stage,'Compiler evaluation');
                assert.equal(at.Initializer,'Baseline');
                assert.equal(at.Evaluator,mode==='retained'?'BuildConstant':'FoldConstant');
                assert.equal(at.Operands,bad?'50000, 50000':'5, 5');
            }
            await move('continue');
            const endFrame = await stack();
            const result = await info();
            if (!runtime) assert.deepEqual([endFrame.line,endFrame.column],[8,30]);
            assert.equal(result.Value,runtime?'41':bad?'GV2015':'25');
            await move('reverseContinue');
            assert.equal((await stack()).line,5);
            assert.equal((await info()).Value,at.Value);
            console.log('PASS VS Code Give',mode,path.basename(doc.fileName),'Mul',at.Value,'→',result.Value,'and rewind');
        } finally {
            api.debug.removeBreakpoints([bp]);
            if (session && !ended) {
                await api.debug.stopDebugging(session);
                await until(()=>ended);
            }
            tracker.dispose();
            end.dispose();
        }
    }
    try {
        const {commands,debuggers,menus} = extension.packageJSON.contributes;
        const id = 'monadsharp.replayGiveBuild';
        assert.equal(commands.find(c=>c.command===id)?.title,'Give: Replay Compiler Evaluation');
        const title = cmd=>menus['editor/title'].find(c=>c.command===cmd);
        const trusted = 'editorLangId == monadsharp && isWorkspaceTrusted && resourcePath in monadsharp.';
        assert.equal(title(id).when,trusted+'buildGiveFiles');
        assert.equal(title('monadsharp.replayGive').when,trusted+'standaloneGiveFiles');
        assert.equal(debuggers.find(d=>d.type==='give-replay').label,'Give replay');
        const normal = await project('Squares',squares);
        await replay(normal,'compiler');
        await replay(normal,'runtime');
        await replay(await project('BuildOnly',squares.replace('Square(input)','input')),'compiler');
        await replay(await project('Retained',squares.replace('Square(5)','Require(true,Square(5))')),'retained');
        const overflow = await project('Overflow',squares.replace('Square(5)','Square(50000)'));
        await replay(overflow,'overflow');
    } finally {
        for (const doc of documents) if (!doc.isClosed) {
            await show(doc);
            await command('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
