// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// From the checkout root: node Experiments/Editor/tests/localRequestDebug.cjs
// Test the inline DAP and the extension-only control boundary without a desktop.
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const LocalRequestDebug = require('../client/localRequestDebug');
const uri = {scheme:'file',fsPath:path.resolve(__dirname,'../../Fulfillment/Api.gv')};
const source = fs.readFileSync(uri.fsPath,'utf8').split('\n');
const providers = [null,'Available','UnitPrice','Publish'];
function event(occurrence, phase) {
    const provider = occurrence ? 'host.Fulfillment.Api.' + providers[occurrence] : null;
    return {occurrence, provider, phase, slot:[null,4,6,22][occurrence]};
}
const held = [1,2].flatMap(id => ['admitted','started','pending'].map(p => event(id,p)));
const draining = [...held,event(0,'cancel-requested'),event(1,'canceled')];
function log(stage, events, publication = 'Checking') {
    return {stage, events, publication, truncated:false, finished:!['held','draining'].includes(stage)};
}
function location(e) {
    const token = providers[e.occurrence] + '(order.';
    const i = source.findIndex(line => line.includes(token));
    assert.ok(i >= 0);
    return {uri,line:i+1,column:source[i].indexOf(token)+1};
}

class EventEmitter {
    event = handler => { this.fire = handler; };
    dispose() {}
}

async function setup(overrides = {}, init = {}, stale = false) {
    const calls = [], sent = [];
    const host = {
        entry:'Fulfillment.Api.Submit', requestId:'17', canPublish:true, maxProviders:3,
        start:() => log('held',held),
        cancel:() => log('draining',draining),
        drain:() => log('canceled',[...draining,event(2,'settled'),event(0,'canceled')],'Absent'),
        release:() => log('completed',[...held,event(2,'settled'),event(1,'settled'),
            event(3,'admitted'),event(3,'started'),event(3,'settled'),event(0,'completed')],'Confirmed'),
        close:() => {}, location, ...overrides
    };
    const {entry, requestId, canPublish, maxProviders} = host;
    const session = {entry, requestId, canPublish, maxProviders, localTable:host.localTable,
        get canSwitch(){return host.canSwitch;}, location:e => host.location(e)};
    for (const key of ['start','cancel','drain','release','close']) {
        session[key] = async reason => {
            calls.push(reason ? key + ':' + reason : key);
            return host[key](reason);
        };
    }
    const adapter = new LocalRequestDebug({EventEmitter},session);
    adapter.onDidSendMessage(m => sent.push(m));
    let seq = 0;
    async function dap(command, args = {}, ok = true) {
        const id = ++seq;
        await adapter.handleMessage({type:'request', seq:id, command, arguments:args});
        const replies = sent.filter(m => m.request_seq === id);
        assert.equal(replies.length,1,command);
        assert.equal(replies[0].success,ok,command);
        return replies[0].body;
    }
    await dap('initialize',init);
    await dap('configurationDone',{},false);
    await dap('launch',{program:'ignored'});
    assert.deepEqual(calls,[]);
    assert.deepEqual(await dap('threads'),{threads:[]});
    if (stale) adapter.invalidate();
    await dap('configurationDone',{},!stale);
    const variables = async id => (await dap('variables',{variablesReference:id})).variables;
    const frame = async (id = 1) => (await dap('stackTrace',{threadId:id})).stackFrames[0];
    return {adapter,host,calls,sent,dap,variables,frame};
}

async function cancelAndReplay() {
    const {adapter,host,calls,sent,dap,variables,frame} = await setup();
    await dap('configurationDone',{},false);
    for (const command of ['next','stepBack','continue','restart','release','drain','cancel','evaluate'])
        await dap(command,{action:'release'},false);
    assert.deepEqual(calls,['start']);
    const peers = (await dap('threads')).threads;
    assert.equal(peers.length,3);
    for (const {id,name} of peers.slice(1)) {
        assert.match(name,/Logical occurrence/);
        const top = await frame(id);
        assert.match(top.name,/^Fulfillment\.Api\.Submit/);
        assert.equal(top.source.path,uri.fsPath);
        const loc = location(event(id-1,'pending'));
        assert.deepEqual([top.line,top.column],[loc.line,loc.column]);
    }
    assert.deepEqual((await dap('scopes',{frameId:1})).scopes.map(s => s.name),
        ['Request','Providers','Publication']);
    assert.equal((await variables(1)).find(v => v.name === 'Request ID').value,'17');
    assert.equal((await variables(3))[0].value,'17');
    const pending = await variables(2);
    assert.equal(pending.length,2);
    assert.ok(pending.every(v => v.value.includes('awaiting provider')));
    const cancel = adapter.control('cancel');
    await assert.rejects(adapter.control('release'));
    assert.equal((await cancel).stage,'draining');
    assert.match((await frame()).name,/cancellation requested.*draining.*UnitPrice/);
    assert.match((await variables(2))[0].value,/cancellation observed/);
    await assert.rejects(adapter.control('release'));
    await dap('continue',{},false);
    assert.equal((await adapter.control('drain')).stage,'canceled');
    assert.match((await frame()).name,/canceled/);
    await dap('stepBack');
    assert.match((await frame()).name,/draining.*UnitPrice.*settled/);
    assert.equal((await variables(3))[1].value,'Absent');
    await dap('stepBack');
    await dap('stepBack');
    await dap('stepBack');
    assert.deepEqual(await variables(2),pending);
    host.location = () => null;
    assert.equal((await frame()).source,undefined);
    assert.ok((await variables(2)).every(v => v.name.includes('unmapped')));
    host.location = () => { throw new Error('pin changed'); };
    assert.match((await frame()).name,/unmapped/);
    await dap('next');
    await dap('continue');
    assert.match((await frame()).name,/canceled/);
    assert.equal(sent.filter(m => m.event === 'terminated').length,0);
    await dap('terminate');
    await adapter.dispose();
    assert.deepEqual(calls,['start','cancel','drain','close:stop']);
    assert.equal(sent.filter(m => m.event === 'terminated').length,1);
}

async function controls() {
    const {adapter,dap,frame,variables,calls} = await setup({requestId:tickets[1]});
    for (const action of ['drain','start','constructor']) await assert.rejects(adapter.control(action));
    assert.equal((await adapter.control('release')).publication,'Confirmed');
    await assert.rejects(adapter.control('release'));
    await dap('stepBack');
    assert.match((await frame()).name,/Publish.*settled/);
    await dap('reverseContinue');
    assert.equal((await variables(3))[0].value,tickets[1]);
    assert.equal((await variables(3))[1].value,'Confirmed');
    await dap('continue');
    await adapter.dispose();
    assert.deepEqual(calls,['start','release','close:dispose']);

    const partial = await setup({start:() => ({...log('held',held.slice(0,3)),truncated:true}),
        cancel:() => ({...log('canceled',held.slice(0,3),'Unknown'),truncated:true})});
    await assert.rejects(partial.adapter.control('release'));
    await partial.adapter.control('cancel');
    assert.match((await partial.frame()).name,/incomplete/);
    assert.equal((await partial.frame()).source,undefined);
    assert.equal((await partial.variables(3))[1].value,'Unknown');
    await partial.dap('stepBack',{},false);
    await partial.adapter.dispose();

    const failed = await setup({release:() => log('failed',[...held,event(0,'cancel-callback-failed'),
        event(1,'failed'),event(2,'settled'),event(0,'failed')],'Unknown')});
    await failed.adapter.control('release');
    assert.match((await failed.frame()).name,/failed/);
    assert.equal((await failed.variables(1)).at(-1).value,'cancel-callback-failed');
    assert.equal((await failed.variables(3))[1].value,'Unknown');
    await failed.adapter.dispose();
}

async function staleProject() {
    const blocked = await setup({}, {}, true);
    await blocked.adapter.dispose();
    assert.deepEqual(blocked.calls,['close:stop']);
    const {adapter,host,sent,frame,variables,calls} = await setup({}, {supportsInvalidatedEvent:true});
    const waiting = [];
    host.location = e => new Promise(resolve => waiting.push(() => resolve(location(e))));
    const peers = variables(2);
    const current = frame();
    assert.equal(waiting.length,3);
    waiting[0](); // One peer has already supplied coordinates.
    await Promise.resolve();
    adapter.invalidate();
    adapter.invalidate();
    waiting[1]();
    waiting[2]();
    assert.ok((await peers).every(v => v.name.includes('unmapped')));
    assert.equal((await current).source,undefined);
    assert.equal(sent.filter(m => m.event === 'invalidated').length,1);
    assert.deepEqual(calls,['start']);
    host.location = location;
    assert.equal((await frame()).source,undefined);
    await assert.rejects(adapter.control('release'));
    await adapter.control('cancel');
    await adapter.control('drain');
    assert.ok((await variables(2)).every(v => v.name.includes('unmapped')));
    await adapter.dispose();
    assert.deepEqual(calls,['start','cancel','drain','close:dispose']);
}

async function lifecycle() {
    let finish;
    const pending = await setup({location:() => new Promise(resolve => { finish = resolve; })});
    const old = pending.frame();
    await pending.adapter.control('cancel');
    finish(location(held[0]));
    assert.equal(await old,undefined);
    await pending.dap('disconnect',{terminateDebuggee:false});
    assert.match(pending.sent.find(m => m.event === 'output').body.output,/Detach.*drain/);
    assert.deepEqual(await pending.dap('threads'),{threads:[]});
    assert.deepEqual(await pending.dap('stackTrace',{threadId:1}),{stackFrames:[],totalFrames:0});
    assert.deepEqual(await pending.dap('scopes',{frameId:1}),{scopes:[]});
    assert.deepEqual(await pending.dap('variables',{variablesReference:3}),{variables:[]});
    await pending.dap('continue',{},false);
    assert.deepEqual(pending.calls,['start','cancel','close:detach']);

    const bad = await setup({cancel:() => log('draining',[event(0,'cancel-requested')])});
    await assert.rejects(bad.adapter.control('cancel'));
    await bad.adapter.dispose();
    assert.deepEqual(bad.calls,['start','cancel','close:stop']);

    const closing = await setup({close:() => { throw new Error('private'); }});
    await closing.dap('terminate');
    assert.ok(closing.sent.some(m => m.body?.output?.includes('Cleanup unconfirmed')));
    await closing.adapter.dispose();

    const broken = await setup({start:() => { throw new Error('private host detail'); }});
    await broken.adapter.dispose();
    assert.doesNotMatch(JSON.stringify(broken.sent),/private host detail/);
    assert.deepEqual(broken.calls,['start','close:stop']);
}

const tickets = ['9007199254740992','9007199254740993'];
const rate = phase => ({occurrence:1, provider:'host.Counter.Rate', slot:4, phase});
const waiting = ['admitted','started','pending'].map(rate);
const stopping = [...waiting,event(0,'cancel-requested')];
const done = [...waiting,rate('settled'),event(0,'completed')];
const quoteSite = {uri:{scheme:'file',fsPath:path.join(__dirname,'Counter.gv')},line:5,column:12};
function counter(requestId, overrides = {}) {
    return setup({
        entry:'Counter.Quote', requestId, canPublish:false, maxProviders:1,
        location:() => quoteSite,
        start:() => ({...log('held',waiting,null),requestId,entry:'Counter.Quote'}),
        cancel:() => log('draining',stopping,null),
        drain:() => log('canceled',[...stopping,rate('settled'),event(0,'canceled')],null),
        release:() => ({...log('completed',done,null),result:'Available, 34 cents'}),
        ...overrides
    });
}
const request = async session => Object.fromEntries((await session.variables(1)).map(v => [v.name,v.value]));

async function quotes() {
    // Same entry, source, slot and occurrence, but distinct request identities.
    const [a,b] = await Promise.all(tickets.map(id => counter(id)));
    for (const [i,s] of [a,b].entries()) {
        assert.equal((await request(s))['Request ID'],tickets[i]);
        assert.deepEqual((await s.dap('scopes',{frameId:1})).scopes.map(v => v.name),['Request','Providers']);
        assert.deepEqual(await s.variables(3),[]);
        assert.equal((await s.dap('threads')).threads[0].name,'Counter.Quote');
        assert.match((await s.frame()).name,/^Counter\.Quote.*Rate/);
        assert.equal((await s.frame(2)).source.path,quoteSite.uri.fsPath);
        assert.equal((await request(s)).Result,undefined);
    }
    a.adapter.invalidate();
    await assert.rejects(a.adapter.control('release'));
    await Promise.all([a.adapter.control('cancel'), b.adapter.control('release')]);
    assert.match((await request(a)).Request,/draining/);
    assert.match((await a.variables(2))[0].value,/awaiting provider/);
    assert.equal((await a.frame()).source,undefined);
    assert.equal((await request(b)).Result,'Available, 34 cents');
    await b.dap('stepBack');
    assert.equal((await request(b)).Result,undefined);
    assert.equal((await b.frame()).source.path,quoteSite.uri.fsPath);
    await a.adapter.control('drain');
    assert.equal((await request(a)).Request,'canceled');
    await b.dap('next');
    assert.equal((await request(b)).Result,'Available, 34 cents');
    assert.equal((await request(b))['Request ID'],tickets[1]);
    assert.deepEqual(await b.variables(3),[]);
    assert.deepEqual(a.calls,['start','cancel','drain']);
    assert.deepEqual(b.calls,['start','release']);
    await Promise.all([a.adapter.dispose(),b.adapter.dispose()]);

    // In separate hosts, even identical tickets do not share mappings or authority.
    const [left,right] = await Promise.all([counter('17'),counter('17',{location:() => null})]);
    assert.equal((await left.frame()).source.path,quoteSite.uri.fsPath);
    assert.equal((await right.frame()).source,undefined);
    await left.adapter.dispose();
    assert.deepEqual(right.calls,['start']);
    await right.adapter.dispose();

    // A local decision with no lookup and no publication field.
    const instant = await counter('9223372036854775807',{start:() => ({
        stage:'completed',events:[event(0,'completed')],finished:true,truncated:false,result:'~'.repeat(256)
    })});
    assert.equal((await request(instant)).Result,'~'.repeat(256));
    assert.deepEqual(await instant.variables(2),[]);
    await assert.rejects(instant.adapter.control('release'));
    await instant.dap('stepBack',{},false);
    assert.deepEqual(instant.calls,['start']);
    await instant.adapter.dispose();

    const failed = await counter('1',{release:() => log('failed',
        [...waiting,rate('failed'),event(0,'failed')],null)});
    await failed.adapter.control('release');
    assert.equal((await request(failed)).Request,'failed');
    assert.equal((await request(failed)).Result,undefined);
    await failed.adapter.dispose();

    const missing = await counter('7',{localTable:true,release:() => ({...log('failed',
        [...waiting,rate('failed'),event(0,'failed')],null),providerError:'MissingRow'})});
    await missing.adapter.control('release');
    assert.equal((await request(missing))['Local provider'],'No matching row in the approved table');
    assert.equal((await request(missing)).Result,undefined);
    await missing.dap('stepBack');
    assert.equal((await request(missing))['Local provider'],undefined);
    await missing.dap('continue');
    assert.equal((await request(missing))['Local provider'],'No matching row in the approved table');
    assert.deepEqual(missing.calls,['start','release']);
    await missing.adapter.dispose();
}

async function pendingLocations() {
    const place = {...quoteSite,endLine:5,endColumn:22};
    const gate = () => {
        let resolve;
        const promise = new Promise(done => { resolve = done; });
        return {promise,resolve};
    };
    for (const pair of [false,true]) for (const action of ['release','cancel','edit','close']) {
        const wait = gate(), leave = gate(), id = tickets[1];
        const rows = waiting.map(e=>({...e}));
        const places = new Map([[rows[2],place]]);
        if (pair) {
            rows.push(...waiting.map(e=>({...e,occurrence:2,slot:3})));
            places.set(rows[5],{...place,line:3,endLine:3,
                inside:{read:'Rate',helper:'Fetch',line:2,column:8,endLine:2,endColumn:19}});
        }
        const stopped = [...rows,event(0,'cancel-requested')];
        const settled = [...places.keys()].map(e=>({...e,phase:'settled'}));
        const zero = action==='release';
        const s = await setup({
            entry:'Counter.Quote',requestId:id,canPublish:false,localTable:true,maxProviders:4096,
            start:()=>log('held',rows,null),
            release:()=>leave.promise, cancel:()=>leave.promise,
            drain:()=>log('canceled',[...stopped,...settled,event(0,'canceled')],null),
            canSwitch:pair, location:e=>places.get(e)
        },{linesStartAt1:!zero,columnsStartAt1:!zero,supportsInvalidatedEvent:true});
        assert.notEqual(s.adapter.log.events[2],rows[2]);
        for (const thread of [1,2]) {
            const f = await s.frame(thread);
            assert.equal(f.source.path,place.uri.fsPath);
            assert.deepEqual([f.line,f.column,f.endLine,f.endColumn],zero?[4,11,4,21]:[5,12,5,22]);
        }
        assert.match((await s.variables(2))[0].name,/Counter\.gv 5:12/);
        if (pair) {
            const f=await s.dap('stackTrace',{threadId:3});
            assert.equal(f.totalFrames,1);
            assert.equal(f.stackFrames[0].line,zero?2:3);
            assert.match((await s.variables(2))[1].value,/Rate call inside Fetch at Counter\.gv 2:8/);
        }
        const switching = pick => s.adapter.switchLookup(pick,()=>true);
        const show = gate(), choice = gate();
        let delayed;
        assert.equal(s.adapter.canSwitch,pair);
        if (pair) {
            const log = s.adapter.log;
            assert.equal(await switching(()=>undefined),false);
            assert.equal(await switching(items=>({...items[0]})),false);
            let active = true;
            assert.equal(await s.adapter.switchLookup(items=>{
                active = false;
                return items[0];
            },()=>active),false);
            assert.equal(await switching(items=>{
                assert.deepEqual(items.map(x=>x.description),['Counter.gv 5:12','Fetch · Counter.gv 3:12']);
                return items[1];
            }),true);
            assert.equal(s.sent.at(-1).body.threadId,3);
            assert.equal(s.adapter.log,log);
            assert.deepEqual(s.calls,['start']);
            delayed = switching(items=>{ show.resolve(items[0]); return choice.promise; });
            await show.promise;
        } else assert.equal(await switching(assert.fail),false);
        for (const bad of [{endLine:4},{endColumn:12},{endColumn:undefined},{endColumn:22.5}]) {
            s.host.location = () => ({...place,...bad});
            assert.equal((await s.frame()).source,undefined);
        }
        // Both requests start before the action. Answer one pair while the
        // transition is pending, and another after the host has replied.
        const late = gate();
        let count = 0;
        const group = 1 + places.size;
        s.host.location = async e => {
            assert(places.has(e));
            await (++count <= group ? wait.promise : late.promise);
            return places.get(e);
        };
        const before = [s.frame(),s.variables(2)], after = [s.frame(pair ? 3 : 2),s.variables(2)];
        assert.equal(count,2*group);
        const changing = action==='close' ? s.dap('disconnect') :
            action==='edit' ? s.adapter.invalidate() : s.adapter.control(action);
        const unmapped = async ([frame,variables])=>{
            assert.equal((await frame)?.source,undefined);
            assert((await variables).every(v=>v.name.includes('unmapped') && !v.value.includes('inside')));
        };
        if (pair) {
            const countBefore = s.sent.length;
            choice.resolve(await show.promise);
            assert.equal(await delayed,false);
            assert(!s.sent.slice(countBefore).some(m=>m.event==='stopped' && m.body.threadId===2));
        }
        assert.equal(s.adapter.canSwitch,false);
        wait.resolve(place);
        await unmapped(before);
        if (action==='release') leave.resolve({...log('completed',[...rows,...settled,event(0,'completed')],null),result:'0'});
        if (action==='cancel') leave.resolve(log('draining',stopped,null));
        await changing;
        late.resolve(place);
        await unmapped(after);
        await unmapped([s.frame(),s.variables(2)]);
        if (action==='cancel') await s.adapter.control('drain');
        if (action==='cancel' || action==='release') {
            while (s.adapter.view.index>2) await s.dap('stepBack');
            assert.match((await s.frame()).name,/pending.*unmapped/);
            await unmapped([s.frame(),s.variables(2)]);
        }
        assert.equal(count,2*group);
        await s.adapter.dispose();
    }
}

async function tableOutcomes() {
    for (const [terminal,field,detail] of [
        [{stage:'completed',result:'9800'}, 'Host result', '9800'],
        [{stage:'failed',hostLimit:'Calls'}, 'Host limit', '65,536 calls'],
        [{stage:'failed',hostLimit:'Visits'}, 'Host limit', '100,000 visits'],
        [{stage:'failed',giveFailure:'Contract'}, 'Give failure', 'Contract'],
        [{stage:'failed',providerError:'MissingRow'}, 'Local provider', 'No matching row in the approved table']
    ]) {
        const s = await counter('1',{localTable:true,release:() => ({...log(terminal.stage,waiting,null),
            truncated:true,...terminal})});
        await s.adapter.control('release');
        const status = await request(s);
        assert.equal(status[field],detail);
        assert.equal(status.Result,undefined);
        assert.match(status.Request,/incomplete prefix/);
        await s.dap('stepBack',{},false);
        await s.dap('continue',{},false);
        assert.deepEqual(s.calls,['start','release']);
        await s.adapter.dispose();
    }
    for (const fields of [{hostLimit:'Other'}, {providerError:'Unknown'}, {giveFailure:'Unexpected'},
        {hostLimit:'Calls',giveFailure:'InvalidValue'}]) {
        const s = await counter('1',{localTable:true,release:() =>
            ({...log('failed',[...waiting,rate('failed'),event(0,'failed')],null),...fields})});
        await assert.rejects(s.adapter.control('release'),/observation unavailable/);
        await s.adapter.dispose();
    }
}

async function refusals() {
    for (const id of [null, 1, 9007199254740992, '0','-1','01','1\n','9223372036854775808'])
        await assert.rejects(counter(id),/identity/);
    for (const overrides of [{canPublish:1},{maxProviders:0},{entry:'Bad\nName'}])
        await assert.rejects(counter('1',overrides),/identity/);

    for (const bad of [
        {providerError:'MissingRow'}, {requestId:tickets[1]}, {requestId:9007199254740992}, {entry:'Other.Quote'},
        {publication:'Confirmed'}, {events:[...waiting,{...rate('started'),occurrence:2},event(0,'completed')]},
        ...['x'.repeat(257),'bad\n','\u007f','\u001b','é',42].map(result => ({result}))
    ]) {
        const s = await counter(tickets[0],{release:() => ({...log('completed',done,null),...bad})});
        await assert.rejects(s.adapter.control('release'),/observation unavailable/);
        await s.adapter.dispose();
        assert.deepEqual(s.calls,['start','release','close:stop']);
    }
    for (const s of [
        await counter('1',{start:() => ({...log('held',waiting,null),result:'too early'})}),
        await setup({start:() => ({...log('completed',[event(0,'completed')],'Confirmed'),result:'wrong grant'})})
    ]) {
        await s.adapter.dispose();
        assert.deepEqual(s.calls,['start','close:stop']);
    }
    const partial = await counter('2',{start:() => ({...log('completed',waiting,null),
        truncated:true,result:'incomplete'})});
    assert.equal((await request(partial)).Result,undefined);
    await partial.adapter.dispose();
}

process.exitCode = 1; // An abandoned pending promise must not look like a pass.
(async () => {
    await cancelAndReplay();
    await staleProject();
    await controls();
    await lifecycle();
    await quotes();
    await pendingLocations();
    await tableOutcomes();
    await refusals();
    console.log('Local request inline DAP mock checks passed');
    process.exitCode = 0;
})().catch(error => { console.error(error); process.exitCode = 1; });
