// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Exercise the actual folder task without installing the Give extension.
// Read only this disposable window's terminal and edit only its lesson copies.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const net = require('node:net');

exports.run=async()=>{
    const api=require('vscode');
    const box=process.env.GIVE_TASK_BOX, dir=process.env.GIVE_TASK_EXAMPLE;
    const log=(...parts)=>fs.appendFileSync(path.join(box,'events'),parts.join(' ')+'\n');
    const label='Give: Run Local HTTP';
    const subscriptions=[];
    const runs=[];
    let stream='', terminal, launchError;
    assert.equal(api.workspace.isTrusted,true);
    assert(path.resolve(dir).startsWith(path.join(api.workspace.workspaceFolders[0].uri.fsPath,'tmp/HTTP lesson ')));
    async function until(name,check,limit=250) {
        for (let i=0;i<limit;i++) {
            if (launchError) throw launchError;
            const value=check();
            if (value) return value;
            await new Promise(r=>setTimeout(r,80));
        }
        throw new Error(name+': '+stream.slice(-600));
    }
    subscriptions.push(api.window.onDidWriteTerminalData(e=>{
        if (terminal && e.terminal!==terminal) return;
        stream+=e.data.replace(/\x1b\[[0-9;?]*[A-Za-z]/g,'').replace(/\r/g,'');
        if (stream.includes('Library path relative')) terminal=e.terminal;
        fs.appendFileSync(path.join(box,'transcript'),e.data);
    }));
    subscriptions.push(api.tasks.onDidStartTaskProcess(e=>{
        if (e.execution.task.name!==label) return;
        const run={execution:e.execution,pid:e.processId};
        log('running',run.pid);
        runs.push(run);
    }));
    subscriptions.push(api.tasks.onDidEndTaskProcess(e=>{
        const run=runs.find(r=>r.execution===e.execution);
        if (run) {run.done=true;run.code=e.exitCode;log('exit',run.pid,e.exitCode);}
    }));
    async function start(caller,library,reject) {
        const file=path.join(dir,caller);
        const doc=await api.workspace.openTextDocument(api.Uri.file(file));
        await api.window.showTextDocument(doc,{preview:false});
        await until('active caller',()=>api.window.activeTextEditor?.document===doc);
        const index=runs.length;
        stream='';
        terminal=undefined;
        log('launch',caller);
        api.commands.executeCommand('workbench.action.tasks.runTask',label).then(
            ()=>{},err=>{launchError=err;});
        const run=await until('explicit task launch',()=>runs[index]);
        await until('caller and library prompt',()=>terminal && stream.includes('Caller: '+file));
        assert(!stream.includes('Listening on '));
        terminal.sendText(library);
        if (reject) {
            await until('task refusal '+reject,()=>run.done && stream.includes(reject),550);
            assert.equal(run.code,1);
            assert(!stream.includes('Listening on ') && !stream.includes('Serving plan '));
            assert(!stream.includes('give-local-http-'),'temporary path in diagnostic');
            log('rejected',reject);
            return stream;
        }
        const address=await until('loopback address',()=>{
            assert(!run.done,'task ended before listening: '+stream.slice(-500));
            return stream.includes('Ctrl+C stops this server.') &&
                /Listening on http:\/\/127\.0\.0\.1:([0-9]+)/.exec(stream);
        },850);
        assert(stream.includes('Library: '+path.join(path.dirname(file),library||'Sheets.gv')));
        run.port=Number(address[1]);
        run.plan=/Serving plan ([a-f0-9]{64})/.exec(stream)[1];
        assert(stream.includes('curl -sS'));
        assert.equal(runs.length,index+1);
        assert(!/^HTTP /m.test(stream));
        log('ready',run.pid,run.port);
        return run;
    }
    async function type(text,expected) {
        const start=stream.length;
        terminal.sendText(text);
        await until('reply to '+text,()=>stream.slice(start).includes(expected));
        assert.equal(stream.slice(start).match(/HTTP (?:200|422) /g)?.length??0,expected.startsWith('HTTP ') ? 1 : 0);
        log('input',text,'=>',expected);
    }
    const price=value=>'HTTP 200 {"success":true,"result":'+value+'}';
    const failure=kind=>'HTTP 422 {"success":false,"failure":"'+kind+'"}';
    function request(run) {
        return new Promise((resolve,reject)=>{
            const req=http.request({hostname:'127.0.0.1',port:run.port,agent:false,method:'POST',path:'/run',
                headers:{'Content-Type':'application/json'}},reply=>{
                let body='';
                reply.on('data',chunk=>body+=chunk);
                reply.on('end',()=>resolve([reply.statusCode,JSON.parse(body)]));
            });
            req.setTimeout(3000,()=>req.destroy(new Error('Request timeout')));
            req.on('error',reject);
            req.end('{"input":13}');
        });
    }
    async function stop(run,ctrlC) {
        assert(!run.done);
        if (ctrlC) terminal.sendText('\x03',false);
        else run.execution.terminate();
        await until('stop task',()=>run.done);
        // VS Code can report termination when it sends the signal, while
        // the process is still shutting down its private child. Verify
        // the actual task exit before probing the old address.
        await until('task process exited',()=>{
            try { process.kill(run.pid,0); return false; }
            catch (err) { if (err.code==='ESRCH') return true; throw err; }
        });
        await assert.rejects(new Promise((resolve,reject)=>{
            const peer=net.createConnection(run.port,'127.0.0.1');
            peer.on('error',reject);
            peer.on('connect',()=>{peer.destroy();resolve();});
        }),{code:'ECONNREFUSED'});
        log(ctrlC?'Ctrl+C':'Terminate Task',run.port);
    }
    try {
        if (fs.existsSync(path.join(box,'units.json'))) {
            await require('./httpUnitsHost.cjs')(api,{box,dir,start,type,price,failure,stop,until,log});
            return;
        }
        const first=await start('LabelStudio/PrintCost.gv','');
        await type('13',price(160));
        if (process.env.GIVE_TASK_IDLE==='1') {
            // Let Kestrel close its own HTTP/1.1 keep-alive connection.
            // No heartbeat or request can keep the terminal socket alive.
            await until('one idle notice',()=>stream.includes('Typed requests are off.'),2200);
            await type('13','No request sent.');
            assert.deepEqual(await request(first),[200,{success:true,result:160}]);
            assert.equal(stream.split('Typed requests are off.').length,2);
            log('Independent request still succeeds after idle');
            fs.writeFileSync(path.join(box,'idle'),'ok');
        }
        if (process.env.GIVE_TASK_CLOSE==='1') {
            // The Python test owns this isolated Code process and checks
            // the task PID and listener after this window is gone.
            fs.writeFileSync(path.join(box,'closing'),JSON.stringify({pid:first.pid,port:first.port}));
            await api.commands.executeCommand('workbench.action.closeWindow');
            await until('window should have closed',()=>false,75);
        }
        await type('-1',failure('Contract'));
        for (const bad of ['','12.5','2147483648']) await type(bad,'No request sent.');
        await type('322122541',failure('Overflow'));
        await type('13',price(160));
        const library=path.join(dir,'LabelStudio','Sheets.gv');
        const body=fs.readFileSync(library,'utf8');
        assert(body.includes('AddInk(60)'));
        fs.writeFileSync(library,body.replace('AddInk(60)','AddInk(70)'));
        await until('saved price warning',()=>stream.includes('Still serving the previous build'));
        await type('13',price(160));
        assert.deepEqual(await request(first),[200,{success:true,result:160}]);
        assert.equal(stream.split('Still serving the previous build').length,2);
        await stop(first,true);
        const edited=await start('LabelStudio/PrintCost.gv','');
        await type('13',price(180));
        assert.deepEqual(await request(edited),[200,{success:true,result:180}]);
        await stop(edited,false);
        const reading=await start('Temperature/Reading.gv','ThermalUnits.gv');
        await type('-179',price(-2));
        await type('1193046294',failure('Overflow'));
        await type('0',price(320));
        await stop(reading,true);
        assert.equal(runs.length,3);
        fs.writeFileSync(path.join(box,'passed'),
            'PASS VS Code Run Task, saved price 160 → 180, explicit restart, typed and independent HTTP, Reading, Ctrl+C and Terminate Task');
    } finally {
        if (process.env.GIVE_TASK_CLOSE==='1') log('explicit cleanup');
        for (const run of runs) if (!run.done) run.execution.terminate();
        for (const sub of subscriptions) sub.dispose();
    }
};
