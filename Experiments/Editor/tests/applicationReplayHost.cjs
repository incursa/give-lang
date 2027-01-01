// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run from the isolated VS Code extension test harness. Exercise public
// commands and DAP requests without reaching into the client's module cache.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

module.exports = async function applicationReplayHost(api,until) {
    const root = path.resolve(__dirname,'../../..');
    const dir = await fs.mkdtemp(path.join(root,'tmp/run-replay.'));
    const docs = [];
    const command = (id,...args)=>api.commands.executeCommand(id,...args);
    const show = doc=>api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    const consoles = [];
    const watch = api.window.onDidOpenTerminal(t=>{ if (t.name === 'Give · Prompt.gv') consoles.push(t); });
    let running;
    async function project(name,source) {
        const file = path.join(dir,name+'.gv');
        await fs.writeFile(file,source);
        await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:path.basename(file)}));
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
        await until(async()=>!(await command('vscode.executeCodeLensProvider',doc.uri))
            .some(lens=>lens.command?.command==='monadsharp.createProject'));
        return doc;
    }

    async function inspect(doc,exit,output,result,locations,dormant) {
        await show(doc);
        let session,ended=false;
        const stops=[];
        const tracker=api.debug.registerDebugAdapterTrackerFactory('give-replay',{
            createDebugAdapterTracker(s) {
                session=s;
                return {onDidSendMessage(m){ if (m.event==='stopped') stops.push(m.body); }};
            }
        });
        const closed=api.debug.onDidTerminateDebugSession(s=>{ if (s.id===session?.id) ended=true; });
        try {
            assert(await command('monadsharp.replayGiveRun',doc.uri));
            await until(()=>stops.length);
            assert.equal(session.configuration.name,'Give last run');
            assert.equal(typeof session.configuration.capture,'string');
            for (const key of ['input','output','events','trace'])
                assert(!(key in session.configuration),'Unexpected '+key+' in the session');
            const thread={threadId:1};
            const move=async cmd=>{
                const count=stops.length;
                await session.customRequest(cmd,thread);
                await until(()=>stops.length>count);
            };
            const info=async()=>{
                const {scopes}=await session.customRequest('scopes',{frameId:1});
                const {variables}=await session.customRequest('variables',{variablesReference:scopes[0].variablesReference});
                return Object.fromEntries(variables.map(v=>[v.name,v.value]));
            };
            const top=(await session.customRequest('stackTrace',thread)).stackFrames[0];
            const at=doc.positionAt(doc.getText().indexOf('main('));
            assert.equal(await fs.realpath(top.source.path),doc.fileName);
            assert.deepEqual([top.line,top.column],[at.line+1,at.character+1]);
            const start=await info();
            await move('continue');
            const last=await info();
            assert.equal(last.Value,String(exit));
            assert.equal(last['Stdout received'],Buffer.byteLength(output)+' bytes');
            assert.equal(last.Result,result);
            assert(!JSON.stringify([start,last,stops]).includes('Tess🪁'));
            await move('stepBack');
            assert.notEqual((await info()).Operation,last.Operation);
            await move('reverseContinue');
            assert.deepEqual(await info(),start);
            const points = locations.map(([line,token])=>({
                line,column:doc.lineAt(line-1).text.indexOf(token)+1
            }));
            assert(points.every(p=>p.column>0));
            if (dormant) points.push({line:dormant});
            const {breakpoints}=await session.customRequest('setBreakpoints',
                {source:{path:doc.fileName},breakpoints:points});
            assert.deepEqual(breakpoints.map(bp=>bp.verified),points.map(p=>p.line!==dormant));
            for (const [line,,op] of locations) {
                await move('continue');
                const frame=(await session.customRequest('stackTrace',thread)).stackFrames[0];
                assert.equal(frame.line,line);
                assert(frame.name.endsWith(op),frame.name);
                assert.equal((await info()).Phase,'settled');
            }
            await move('reverseContinue');
            assert.equal((await session.customRequest('stackTrace',thread)).stackFrames[0].line,locations[0][0]);
        } finally {
            if (session && !ended) {
                await api.debug.stopDebugging(session);
                await until(()=>ended);
            }
            closed.dispose();
            tracker.dispose();
        }
    }

    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        const chain=Array.from({length:150},(_,i)=>'var v'+i+' = '+(i?'v'+(i-1):'n')+' + 1;').join('\n');
        const split=await project('Split','namespace Orders;\npublic int main(int n){\n'+chain+'\nreturn v149;\n}\n');
        const value=await command('monadsharp.runGive',{input:'4'});
        assert.equal(Number(JSON.parse(value)),154);
        await inspect(split,0,value,'154',[[3,'n +','Add'],[152,'v148 +','Add']]);

        const receipt=await project('Receipt',await fs.readFile(path.join(root,'examples/learn/Receipt.gv'),'utf8'));
        const text=await command('monadsharp.runGive',{input:'0'});
        assert.match(text,/positive box count/);
        await inspect(receipt,3,text,undefined,[[5,'Console.WriteLine','WriteLine'],[10,'Console.WriteLine','WriteLine']],7);

        const ask=await project('Prompt',await fs.readFile(path.join(root,'Experiments/ConsoleChecks/Prompt.gv'),'utf8'));
        running=command('monadsharp.runGive',ask.uri);
        await until(()=>consoles.length);
        consoles[0].sendText('Tess🪁');
        consoles[0].sendText('4');
        const answer=await running;
        assert.equal(answer,'Name? Count? Tess🪁: 4');
        await until(()=>!api.window.terminals.includes(consoles[0]));
        await inspect(ask,0,answer,undefined,[[6,'Console.ReadLine','ReadLine'],[8,'Console.ReadLine','ReadLine']]);
        await inspect(ask,0,answer,undefined,[[6,'Console.ReadLine','ReadLine'],[8,'Console.ReadLine','ReadLine']]);
        assert.equal(consoles.length,1);
        console.log('PASS VS Code replay of retained main, nonzero exit, two rewinds of one interactive Console run');
    } finally {
        watch.dispose();
        for (const t of consoles) t.dispose();
        await Promise.resolve(running).catch(()=>{});
        for (const doc of docs) if (!doc.isClosed) {
            await show(doc);
            await command('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
