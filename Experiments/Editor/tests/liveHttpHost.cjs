// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const {post} = require('./httpClient.cjs');

module.exports = async function live(api, {app,lib,box,record,show,selected,command,until,bind}) {
    const closeWindow=fs.existsSync(path.join(box,'closing-test'));
    const sessions=[];
    const tracker=api.debug.registerDebugAdapterTrackerFactory('give-http',{
        createDebugAdapterTracker(session) {
            const s={session,stops:[],log:[],messages:[],ended:false};
            sessions.push(s);
            return {
                onWillReceiveMessage(m) {
                    if (m.command==='setBreakpoints') s.messages.push(m);
                },
                onDidSendMessage(m) {
                    if (m.event==='output') s.log.push(m.body.output);
                    if (m.event==='stopped') s.stops.push(m.body);
                    if (m.event==='thread' || m.command==='setBreakpoints') s.messages.push(m);
                    if (m.type==='response' && !m.success) record('DAP refused '+m.command+' '+m.message);
                }
            };
        }
    });
    const terminated=api.debug.onDidTerminateDebugSession(d=>{
        const s=sessions.find(s=>s.session.id===d.id);
        if (s) s.ended=true;
    });
    async function launch(factor='254') {
        const n=sessions.length;
        await show(app);
        const answer=await command('debugGiveHttp');
        assert(answer,'Debug Local HTTP did not launch');
        const s=await until('HTTP session',()=>sessions[n]);
        const url=await until('listening',()=>s.log.join('').match(/Listening on (http:\/\/127\.0\.0\.1:\d+)/)?.[1]);
        const log=s.log.join('');
        assert(log.includes(app.fileName) && log.includes(lib.fileName));
        assert(log.includes("curl -q --noproxy '*' -sS -i ") && log.includes(url+'/run'));
        const plan=log.match(/Plan +([0-9a-f]{64})/)[1];
        assert.equal(plan==='78343e1ff5fbaa4db484c932a4bd0f2e3ad068ac478d30627cd4d89a3a5d1bf4',factor==='254');
        await until('HTTP breakpoint',()=>s.messages.some(r=>
            r.arguments?.source?.path===lib.fileName && r.arguments.breakpoints.some(b=>b.line===11) &&
            s.messages.some(a=>a.request_seq===r.seq && a.body.breakpoints.some(b=>b.verified))));
        record('Live '+url+' · '+app.fileName+' + '+lib.fileName);
        const ask=(cmd,args)=>s.session.customRequest(cmd,args);
        const inspect=async (index, line, name, value, socket, reason='breakpoint')=>{
            const stop=await until('HTTP '+name+' '+index,()=>s.stops[index]);
            assert.equal(stop.reason,reason);
            const threadId=stop.threadId;
            const response=await ask('stackTrace',{threadId});
            const [frame]=response.stackFrames;
            assert.equal(response.totalFrames,1);
            assert.deepEqual([frame.source.path,frame.line],[lib.fileName,line]);
            const {scopes}=await ask('scopes',{frameId:frame.id});
            const vars=async i=>(await ask('variables',{variablesReference:scopes[i].variablesReference})).variables;
            const info=Object.fromEntries((await vars(0)).map(v=>[v.name,v.value]));
            assert.deepEqual([info.Request,info['Completed operation'],info.Settlement,info.Value??info.Fault],
                ['POST #'+threadId,name,name.split(' ')[0].slice(1),value]);
            const sources=await vars(2);
            if (name==='#8 Mul') {
                assert(sources.some(v=>v.name==='Call 1' && v.value===app.fileName+':6:12'));
                assert.deepEqual((await vars(1)).map(v=>v.value),[value==='Overflow'?'8454661':'12',factor]);
            }
            await until('show '+name,()=>{
                const view=api.window.activeTextEditor;
                return view?.document===lib && view.selection.start.line===line-1 &&
                    view.selection.start.character===frame.column-1;
            });
            if (socket) {
                assert(!socket.received());
                assert.equal(socket.req.socket.bytesRead,0);
            }
            record('Held POST #'+threadId+' '+name+' '+value+' line '+line+' '+reason+
                (selected(lib,'distance.amount * TenthsPerInch') ? ' range' : ' caret'));
            return threadId;
        };
        return Object.assign(s,{ask,url,inspect});
    }
    const noListener=async s=>{
        await until('debug HTTP session ended',()=>s.ended);
        await assert.rejects(post(s.url,12).reply,{code:'ECONNREFUSED'});
    };
    try {
        const s=await launch();
        if (closeWindow) {
            fs.writeFileSync(path.join(box,'listen'),s.url);
            await s.inspect(0,11,'#6 Copy','12');
            fs.writeFileSync(path.join(box,'held'),'Copy');
            await until('independent waiting socket',()=>fs.existsSync(path.join(box,'confirmed')));
            fs.writeFileSync(path.join(box,'closing'),'held');
            await api.commands.executeCommand('workbench.action.closeWindow');
            await until('private window should have closed',()=>false);
        }
        const first=post(s.url,12);
        const threadId=await s.inspect(0,11,'#6 Copy','12',first);
        assert.equal((await post(s.url,22).reply)[0],409);
        const step=async () => api.commands.executeCommand('workbench.action.debug.stepOver');
        await step();
        assert.equal(await s.inspect(1,6,'#7 Const','254',first,'step'),threadId);
        await step();
        assert.equal(await s.inspect(2,11,'#8 Mul','3048',first,'step'),threadId);
        await api.commands.executeCommand('workbench.action.debug.continue');
        assert.deepEqual(await first.reply,[200,{success:true,result:3048}]);
        record('Workbench Step Over twice and Continue, HTTP 200 after one POST, other POST 409');

        const second=post(s.url,8454661);
        const secondId=await s.inspect(3,11,'#6 Copy','8454661',second);
        assert.notEqual(threadId,secondId);
        await s.ask('continue',{threadId:secondId});
        await s.inspect(4,11,'#8 Mul','Overflow',second);
        await s.ask('continue',{threadId:secondId});
        assert.deepEqual(await second.reply,[422,{success:false,failure:'Overflow'}]);
        const recovery=post(s.url,12);
        const thirdId=await s.inspect(5,11,'#6 Copy','12',recovery);
        await s.ask('continue',{threadId:thirdId});
        await s.inspect(6,11,'#8 Mul','3048',recovery);
        await s.ask('continue',{threadId:thirdId});
        assert.deepEqual(await recovery.reply,[200,{success:true,result:3048}]);
        record('HTTP 422 then 200 on same live listener');
        const canceled=post(s.url,12);
        await s.inspect(7,11,'#6 Copy','12',canceled);
        await api.debug.stopDebugging(s.session);
        await noListener(s);
        assert([503,'ECONNRESET'].includes(await canceled.reply.then(v=>v[0],e=>e.code)));
        record('Explicit Stop with held request, listener closed');

        async function change(from,to) {
            const view=await show(lib);
            const index=lib.getText().indexOf(from);
            assert(index>0);
            const range=new api.Range(lib.positionAt(index),lib.positionAt(index+from.length));
            assert(await view.edit(e=>e.replace(range,to)));
            assert(await lib.save());
        }
        const before=await launch();
        const interrupted=post(before.url,12);
        await before.inspect(0,11,'#6 Copy','12',interrupted);
        await change('254','250');
        await noListener(before);
        assert([503,'ECONNRESET'].includes(await interrupted.reply.then(v=>v[0],e=>e.code)));
        await bind(lib,app);
        const changed=await command('testGiveBound');
        assert.deepEqual(changed.mismatch,{index:1,input:12,mode:'checked',expected:'3048',actual:'3000'});
        record('Saved cases detected the library edit before restart. Case 1 expected 3048, got 3000.');
        const after=await launch('250');
        const updated=post(after.url,12);
        const id=await after.inspect(0,11,'#6 Copy','12',updated);
        await after.ask('continue',{threadId:id});
        await after.inspect(1,11,'#8 Mul','3000',updated);
        await after.ask('continue',{threadId:id});
        assert.deepEqual(await updated.reply,[200,{success:true,result:3000}]);
        await change('250','254');
        await noListener(after);
        record('Edited 254 to 250 while paused. Explicit rebind served 3000, restore closed idle listener.');

        await bind(lib,app);
        const other=await launch();
        const pending=post(other.url,12);
        await other.inspect(0,11,'#6 Copy','12',pending);
        const manifest=lib.fileName+'.json';
        fs.writeFileSync(manifest+'.new',fs.readFileSync(manifest));
        fs.renameSync(manifest+'.new',manifest);
        await noListener(other);
        assert([503,'ECONNRESET'].includes(await pending.reply.then(v=>v[0],e=>e.code)));
        record('Identical library project replacement closed held session and listener');
    } finally {
        if (closeWindow) record('explicit cleanup');
        tracker.dispose();
        terminated.dispose();
        for (const s of sessions) if (!s.ended) await api.debug.stopDebugging(s.session);
    }
};
