// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
// Simulated VS Code commands and DAP transport, real tool bundle, saved pins,
// compiler, async runner and in-memory receiver. The desktop gate is separate.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {appPaths} = require('../client/extension');
const profiles = require('../client/profile');
const {fixture,mock,quoteFixture} = require('./localRequestProject.cjs');
const {register} = require('../client/localRequestLaunch');
const root = path.resolve(__dirname,'../../..');

class Emitter {
    listeners = new Set();
    event = f => { this.listeners.add(f); return {dispose:()=>this.listeners.delete(f)}; };
    fire(value) { for (const listener of this.listeners) listener(value); }
    dispose() { this.listeners.clear(); }
}

function setup(dir,revision) {
    const m = mock(dir,revision);
    const {api,doc,context} = m;
    const commands = new Map(), errors = [], choices = [], messages = [], notices = [];
    const state = {active:false,starts:0,inputs:[],sessions:new Map()};
    const changed = new Emitter(), ended = new Emitter();
    function focus(id) {
        const item = state.sessions.get(id);
        api.debug.activeDebugSession = item?.session;
        adapter = item?.adapter;
        changed.fire(item?.session);
    }
    let descriptor, adapter, seq = 0;
    doc.positionAt = n => {
        const lines = doc.getText().slice(0,n).split('\n');
        return {line: lines.length-1,character:lines.at(-1).length};
    };
    const dap = async (command, args = {}, ok = true) => {
        const id = ++seq;
        await adapter.handleMessage({type:'request',seq:id,command,arguments:args});
        const answer = messages.filter(r => r.type === 'response' && r.request_seq === id);
        assert.equal(answer.length,1,command);
        assert.equal(answer[0].success,ok,command+' · '+answer[0].message);
        return answer[0].body;
    };
    api.EventEmitter = Emitter;
    api.DebugAdapterInlineImplementation = class { constructor(a) { this.implementation = a; } };
    api.commands = {
        registerCommand(key,run) { commands.set(key,run); return {dispose:()=>commands.delete(key)}; },
        executeCommand(cmd,key,value) {
            assert.equal(cmd,'setContext');
            assert.match(key,/^monadsharp\.localRequest\.(cancel|drain|release|switch)$/);
            state[key.split('.').pop()]=value;
            state.active=state.cancel || state.drain || state.release;
        }
    };
    api.window = {
        activeTextEditor:{document:doc},
        setStatusBarMessage(text) { notices.push(text); },
        showErrorMessage(text) { errors.push(text); },
        async showInputBox({validateInput,value}) {
            state.suggested=value;
            for (const wrong of ['','0','01','1e3','-1','1.1',' 12','9223372036854775808']) assert(validateInput(wrong));
            for (const right of ['1','9007199254740993','9223372036854775807']) assert(!validateInput(right));
            return state.inputs.shift();
        },
        async showQuickPick(options) {
            assert.equal(options[0]?.label ?? options[0],'Cancel');
            const choice=choices.shift();
            assert(choice,'unexpected confirmation prompt');
            if (typeof choice === 'function') return choice(options);
            const selected=options.find(x=>(x.scenario ?? x.label ?? x)===choice);
            assert(selected,choice);
            return selected;
        }
    };
    api.debug = {
        onDidChangeActiveDebugSession:changed.event,onDidTerminateDebugSession:ended.event,
        registerDebugAdapterDescriptorFactory(type, factory) {
            assert.equal(type,'give-local-request');
            descriptor = configuration => factory.createDebugAdapterDescriptor({id:String(state.starts),configuration});
            return {dispose(){}};
        },
        async startDebugging(folder, config) {
            ++state.starts;
            assert.deepEqual(Object.keys(config).sort(),['capture','name','request','type']);
            const bad = /Debug Local Request/;
            for (const change of [{capture:'invented'},{program:'another'},{args:[]},{preLaunchTask:'something'},
                {request:'attach'},{type:'other'},{name:'other'}])
                assert.throws(()=>descriptor({...config,...change}),bad);
            if (state.refuse) return false;
            const id=String(state.starts);
            state.sessions.set(id,{session:{id,configuration:config},adapter:descriptor(config).implementation});
            focus(id);
            assert.throws(()=>descriptor(config),bad);
            adapter.onDidSendMessage(r=>messages.push(r));
            await dap('initialize',{supportsInvalidatedEvent:true});
            await dap('launch');
            assert(!adapter.log);
            await dap('configurationDone');
            assert.equal(adapter.log?.stage,state.immediate ? 'completed' : 'held',JSON.stringify(messages.slice(-4)));
            await dap('configurationDone',{},false);
            return true;
        }
    };
    context.subscriptions=[];
    register(api,context,m.client,m.update,appPaths,2);
    assert.throws(()=>descriptor({capture:'no launch'}),/Debug Local Request/);
    const run = (action,...args) => commands.get('monadsharp.'+action+'LocalRequest')(...args);
    const start = async (requestId,scenario='standard') => {
        if (requestId) state.inputs.push(requestId);
        state.immediate=scenario==='local';
        choices.push(requestId ? scenario : 'submit');
        const result = await run('debug');
        assert.equal(result,true,errors.at(-1));
        assert.equal(state.active,!state.immediate);
    };
    const frame = async threadId => (await dap('stackTrace',{threadId})).stackFrames[0];
    const variables = async variablesReference => (await dap('variables',{variablesReference})).variables;
    const cleanup = async () => {
        for (const item of state.sessions.values()) await item.adapter.dispose();
        context.subscriptions.forEach(x=>x.dispose());
        assert(!state.active);
        assert.equal(commands.size,0);
        m.cleaned();
    };
    return {...m,run,start,dap,focus,ended,choices,frame,variables,errors,state,messages,notices,cleanup};
}

async function exercise(dir, test) {
    const t=setup(dir);
    try { await test(t); }
    finally { await t.cleanup(); }
}

async function quoteTests(dir) {
    const low='9007199254740992', high='9007199254740993';
    const request=async t=>Object.fromEntries((await t.variables(1)).map(v=>[v.name,v.value]));
    for (const revision of [0,1]) {
        quoteFixture(dir,undefined,revision);
        const t=setup(dir,revision);
        try {
            for (const bad of ['01',Number(low),'9223372036854775808',{requestId:low}]) {
                assert.equal(await t.run('debug',bad),undefined);
                assert.match(t.errors.pop(),/positive decimal suggestion/);
            }
            assert.equal(await t.run('debug',low),false);
            assert.equal(t.state.suggested,low);
            t.state.inputs.push(high);
            t.choices.push('Cancel');
            assert.equal(await t.run('debug',low),false);
            t.state.inputs.push('01');
            await t.run('debug');
            assert.match(t.errors.pop(),/positive decimal/);
            assert.equal(t.state.starts,0);
            await t.start(low);
            await t.start(high);
            assert(t.state.release);
            for (const [id,number] of [['1',low],['2',high]]) {
                t.focus(id);
                assert.equal((await request(t))['Request ID'],number);
                assert.deepEqual((await t.dap('scopes',{frameId:1})).scopes.map(s=>s.name),['Request','Providers']);
                assert.deepEqual(await t.variables(3),[]);
                assert.deepEqual((await t.dap('threads')).threads.map(x=>x.id),[1,2]);
                const f=await t.frame(2);
                assert.equal(f.source.path,t.doc.uri.fsPath);
                assert.equal(f.line,21);
                assert.match(f.name,/Counter.Rate/);
                await t.dap('release',{},false);
            }
            assert.equal(await t.run('cancel'),'draining');
            assert(t.state.drain && !t.state.release);
            t.focus('1');
            assert(t.state.release && !t.state.drain);
            assert.equal(await t.run('release'),'completed');
            assert(!t.state.active);
            const result=await request(t);
            assert.equal(result.Result,'Available, '+(revision ? 51 : 34)+' cents');
            await t.dap('stepBack');
            assert.equal((await request(t)).Result,undefined);
            await t.dap('continue');
            assert.deepEqual(await request(t),result);
            t.focus('2');
            assert.match((await request(t)).Request,/draining/);
            assert.equal(await t.run('drain'),'canceled');
            assert.equal((await request(t))['Request ID'],high);
            assert.equal((await request(t)).Result,undefined);
            assert.equal(t.state.starts,2);
            assert.deepEqual(t.errors,[]);
        } finally { await t.cleanup(); }

        const stale=setup(dir,revision);
        try {
            await stale.start(high);
            quoteFixture(dir,undefined,1-revision);
            assert.equal((await stale.frame(2)).source,undefined);
            assert(!stale.state.release);
            quoteFixture(dir,undefined,revision);
            assert.equal((await stale.frame(2)).source,undefined);
            await stale.run('release');
            assert.match(stale.errors.pop(),/no longer current/);
            assert.equal(await stale.run('cancel'),'draining');
            assert.equal(await stale.run('drain'),'canceled');
        } finally { await stale.cleanup(); }
    }
    const examples=setup(dir,1);
    try {
        for (const [i,scenario,result] of [[11,'available','Available, price skipped'],[12,'overflow',null],
            [13,'missing','Unavailable'],[14,'free','Available, 0 cents'],[15,'local','Available, 0 cents']]) {
            await examples.start(String(i),scenario);
            if (scenario!=='local') assert.equal(await examples.run('release'),result ? 'completed' : 'failed');
            const view=await request(examples);
            assert.equal(view.Result,result ?? undefined);
            assert.equal(view.Request,result ? 'completed' : 'failed');
            assert.equal((await examples.variables(2)).length,scenario==='local' ? 0 : 1);
            await examples.dap('terminate');
        }
        assert.deepEqual(examples.errors,[]);
    } finally { await examples.cleanup(); }
    console.log('PASS concurrent quote tickets, stale tariff withdrawal, rewind, skipped and checked costs, no publisher');
}

async function main(dir) {
    await quoteTests(dir);
    fixture(dir);
    await exercise(dir,async t=>{
        t.choices.push('Cancel');
        assert.equal(await t.run('debug','18'),undefined);
        assert.match(t.errors.pop(),/suggestion/);
        assert.equal(await t.run('debug'),false);
        assert.equal(t.state.starts,0);
        t.state.refuse=true;
        t.choices.push('submit');
        assert.equal(await t.run('debug'),false);
        t.cleaned();
        await t.run('release');
        assert.match(t.errors.pop(),/Select a local/);
        t.workspace.isTrusted=false;
        await t.run('debug');
        assert.match(t.errors.pop(),/trusted/);
        assert.equal(t.state.starts,1);
    });
    await exercise(dir,async t=>{
        await t.start();
        assert.equal(t.state.switch,false);
        assert.equal(await t.run('switch'),false);
        t.choices.push('submit');
        await t.run('debug');
        assert.match(t.errors.pop(),/Stop the existing/);
        assert.deepEqual((await t.dap('threads')).threads.map(x=>x.id),[1,2,3]);
        for (const [id,site,line,column] of [[2,'Available',11,17],[3,'UnitPrice',12,17]]) {
            const f = await t.frame(id);
            assert(f.name.includes(site));
            assert.deepEqual([f.source?.path,f.line,f.column],[t.doc.uri.fsPath,line,column]);
        }
        assert((await t.variables(2)).every(x=>x.value.startsWith('pending')));
        assert.equal((await t.variables(3))[1].value,'Checking');
        for (const cmd of ['continue','stepBack','release','restart']) await t.dap(cmd,{},false);
        assert.equal(await t.run('cancel'),'draining');
        assert.match((await t.variables(2))[0].value,/cancellation observed/);
        assert.match((await t.variables(2))[1].value,/pending/);
        assert.equal(await t.run('drain'),'canceled');
        await t.dap('stepBack');
        assert.match((await t.frame(1)).name,/UnitPrice.*settled/);
        assert.equal((await t.variables(3))[1].value,'Absent');
        await t.dap('continue');
        assert.equal((await t.variables(1))[0].value,'canceled');
        await t.dap('disconnect',{terminateDebuggee:true});
        assert(!t.state.active);
    });
    await exercise(dir,async t=>{
        await t.start();
        t.choices.push('Cancel','Allow one in-memory publication');
        await t.run('release',{approved:true});
        assert.equal((await t.variables(3))[1].value,'Checking');
        assert.equal(await t.run('release'),'completed');
        await t.run('release');
        assert.match(t.errors.pop(),/not waiting/);
        await t.dap('stepBack');
        const published = await t.frame(1);
        assert.match(published.name,/Publish.*settled/);
        assert.deepEqual([published.line,published.column],[15,19]);
        await t.dap('reverseContinue');
        assert.equal((await t.variables(3))[1].value,'Confirmed');
        await t.dap('continue');
        assert.equal((await t.variables(1))[0].value,'completed');
        assert.equal(t.state.starts,1);
        await t.dap('terminate');
    });
    for (const disk of [false,true]) await exercise(dir,async t=>{
        await t.start();
        const file = t.uri('binary.json').fsPath;
        const original = fs.readFileSync(file);
        try {
            t.choices.push(options=>{
                if (disk) fs.appendFileSync(file,' ');
                else t.emit('edit',{document:t.other,contentChanges:[{}]});
                return options[1];
            });
            await t.run('release');
            assert.match(t.errors.pop(),/no longer current|Unexpected binary/);
        } finally { if (disk) fs.writeFileSync(file,original); }
        assert(t.messages.some(e=>e.event==='invalidated'));
        assert.equal((await t.frame(1)).source,undefined);
        assert((await t.variables(2)).every(x=>x.name.includes('unmapped')));
        assert.equal(await t.run('cancel'),'draining');
        assert.equal(await t.run('drain'),'canceled');
    });
    await exercise(dir,async t=>{
        await t.start();
        await t.dap('disconnect',{terminateDebuggee:false});
        assert(t.messages.some(x=>x.event==='output' && x.body.output.includes('Detach')));
        assert(!t.messages.some(x=>x.event==='output' && x.body.output.includes('unconfirmed')));
        assert(!t.state.active);
    });
    console.log('PASS bound Fulfillment command, one-use launch, three sites, cleanup, journal, stale source and pin');
}

fs.mkdirSync(path.join(root,'tmp'),{recursive:true});
const dir=fs.mkdtempSync(path.join(root,'tmp','fulfillment-launch.'));
main(dir).catch(error=>{console.error(error); process.exitCode=1;}).finally(()=>{
    profiles.clearPackage();
    profiles.projects.clear();
    fs.rmSync(dir,{recursive:true,force:true});
});
