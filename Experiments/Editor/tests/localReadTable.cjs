// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const {review,choose,pendingLookup} = require('../client/localReadTable');
const profiles = require('../client/profile');
const connect = require('../client/localRequestHost');
const {mock,tableFixture,supplierFixture} = require('./localRequestProject.cjs');

const source = 'Desk.gv', receipt = source+'.binding.json', data = source+'.reads.json';
const hash = bytes => createHash('sha256').update(bytes).digest('hex');

async function test(dir) {
    const saved = tableFixture(dir);
    const pin = saved.identity.modules[0].sha256;
    const files = [source,source+'.json',data,receipt];
    const start = () => mock(dir,0,{
        sources:[source], recordEntries:[], files:Object.fromEntries(files.map(name=>[name,true])),
        versions:[{pins:{'shelf.json':pin}}]
    });

    const m = start();
    const guard = await m.start();
    const entry = 'Bookshop.Desk.Order', name = 'host.Bookshop.Shelf.OnHand';
    assert.equal(guard.registration.entry,entry);
    assert.equal(guard.registration.canPublish,false);
    assert.deepEqual(guard.registration.operations,[name]);
    assert.deepEqual(guard.registration.table,{source,grantSha256:saved.grantSha256,modules:['shelf.json']});
    assert.equal(saved.grantSha256,hash(JSON.stringify(saved.identity)));
    assert.equal(guard.hashes['application.json'],saved.identity.packageSha256);
    for (const file of [...files,'shelf.json'])
        assert.equal(guard.files[file],fs.readFileSync(path.join(dir,file),'base64'));

    function prompt(input,approve) {
        let shown = false;
        return {
            get shown(){ return shown; },
            async showInputBox(options) {
                assert.ok(options.title.includes(name));
                for (const text of ['-2147483648','-1','0','17','2147483647'])
                    assert.equal(options.validateInput(text),undefined);
                for (const text of ['','+2','2\n','-0','-2147483649','2147483648','01','2.0',' 1'])
                    assert.ok(options.validateInput(text));
                return input;
            },
            async showQuickPick(items) {
                shown = true;
                assert.deepEqual(items.map(i=>i.label),['Cancel','Start one read-only request']);
                assert.equal(items[1].description,entry+'('+input+')');
                assert.ok(items[1].detail.includes(name) && items[1].detail.includes(saved.grantSha256));
                return approve ? items[1] : items[0];
            }
        };
    }
    // Untrusted command arguments can suggest only the input, never consent.
    for (const args of [['1',true],['1',saved.grantSha256],[{input:2}],[-1],['01'],['2147483648']])
        await assert.rejects(choose({},guard,args),/signed integer/);
    const skipped = prompt(undefined,true);
    assert.equal(await choose(skipped,guard,[]),undefined);
    assert.equal(skipped.shown,false);
    const declined = prompt('2',false);
    assert.equal(await choose(declined,guard,['2']),undefined);
    assert.ok(declined.shown);
    for (const input of ['-2147483648','0','2147483647']) {
        const request = await choose(prompt(input,true),guard,['2']);
        assert.equal(request.scenario,'table');
        assert.equal(request.input,Number(input));
        assert.ok(BigInt(request.requestId) > 0n && BigInt(request.requestId) < (1n<<63n));
        assert.ok(Object.isFrozen(request));
    }
    m.emit('write',m.uri(receipt));
    await assert.rejects(guard.check(),/no longer current/);
    m.cleaned();

    const invalid = start();
    const validate = (pins = invalid.binding.pins) => review(invalid.doc,{pins,recordEntries:[]});
    for (const pins of [[],[{uri:invalid.uri('shelf.json'),sha256:'0'.repeat(64)}],
        ...['../shelf.json','application.json',source,data,receipt,'bad*.json'].map(file=>[{uri:invalid.uri(file),sha256:pin}])])
        await assert.rejects(validate(pins));
    const savedPath = path.join(dir,receipt);
    const original = fs.readFileSync(savedPath);
    for (const edit of [r=>{ r.hostPath='custom'; }, r=>{ r.grantSha256='0'.repeat(64); },
        r=>{ r.identity.input=1; }, r=>{ r.identity.read.effect='ordered'; },
        r=>{ r.identity.host='Foreign'; }, r=>{ r.identity.read.output='long'; },
        r=>{ r.identity.source.file='../Desk.gv'; }, r=>{ r.identity.read.name='Other'; }]) {
        const r = structuredClone(saved);
        edit(r);
        if (r.grantSha256 === saved.grantSha256) r.grantSha256 = hash(JSON.stringify(r.identity));
        fs.writeFileSync(savedPath,JSON.stringify(r));
        await assert.rejects(validate());
    }
    fs.writeFileSync(savedPath,original);

    for (const file of [...files,'shelf.json']) {
        const fresh = start();
        const active = await fresh.start();
        const filename = path.join(dir,file);
        const bytes = fs.readFileSync(filename);
        fs.appendFileSync(filename,' ');
        await assert.rejects(active.check());
        fs.writeFileSync(filename,bytes);
        await assert.rejects(active.check(),/no longer current/);
        assert.equal(fresh.count(),1);
        fresh.cleaned();
    }
    const during = start(), confirming = await during.start();
    const ui = prompt('2',true);
    ui.showInputBox = () => { during.emit('delete',during.uri(data)); return '2'; };
    await assert.rejects(choose(ui,confirming,[]));
    assert.equal(ui.shown,false);
    during.cleaned();

    // Use the actual kit process, framing and stream reader. An incomplete
    // log cannot erase a known terminal outcome or disable later lookups.
    const visits = 'namespace Bookshop.Desk; import Bookshop.Shelf; '+
        'public int Order(int n) { var sum = 0; '+
        'for (var i = 0; i < n; i++) { sum = sum + Restock(3); } return sum; }';
    for (const [program,input,stage,result,calls,extra] of [
        [null,6,'failed',null,1,{giveFailure:'Contract'}],
        [null,7,'failed',null,1,{providerError:'MissingRow'}],
        [visits,1400,'completed','9800',1400,{truncated:true}],
        [visits,65537,'failed',null,65536,{truncated:true,hostLimit:'Calls'}]
    ]) {
        if (program && input === 1400) tableFixture(dir,undefined,false,program);
        const model = start();
        const project = await model.start();
        const ticket = {requestId:'9007199254740993',scenario:'table',input};
        let closed;
        const session = connect(model.context.extensionPath,project,ticket,reason=>{closed=reason;});
        try {
            const first = await session.start();
            assert.equal(first.stage,'held');
            assert.equal(first.calls,1);
            assert.equal(first.pendingSites,undefined);
            assert.equal(await session.location(first.events[2]),null);
            const reply = await session.release();
            assert.equal(reply.finished,true);
            assert.equal(reply.stage,stage);
            assert.equal(reply.result,result);
            assert.equal(reply.calls,calls);
            assert.equal(reply.writes,0);
            assert.equal(reply.events.length,extra.truncated ? 4096 : 5);
            for (const [key,value] of Object.entries(extra)) assert.equal(reply[key],value);
            assert.equal(await session.location(reply.events[0]),null);
        } finally { await session.close('stop'); }
        assert.equal(closed,'stop');
        model.cleaned();
    }
}

async function supplier(dir) {
    const variants=supplierFixture(dir);
    const desk=path.join(dir,'Supply desk');
    const pins=Object.fromEntries(['map.json','length.json','bins.json','stock.json'].map(name=>
        [name,hash(fs.readFileSync(path.join(desk,name)))]));
    const model=mock(desk,0,{
        sources:[source],recordEntries:[],versions:[{pins}],
        files:Object.fromEntries([source,source+'.json',data,receipt].map(name=>[name,true]))
    });
    const project=await model.start(), other=await model.start();
    const ticket={requestId:'9007199254740993',scenario:'table',input:2};
    const session=guard=>connect(model.context.extensionPath,guard,ticket,()=>{});
    const a=session(project), b=session(other);
    try {
        const one=await a.start(), two=await b.start();
        const row=one.events[2], peer=two.events[2];
        assert.deepEqual(row,peer);
        assert.notEqual(one.run,two.run);
        const at={uri:model.doc.uri,line:9,column:42,endLine:9,endColumn:58};
        assert.deepEqual(await a.location(row),at);
        assert.deepEqual(await b.location(peer),at);
        for (const e of [peer,{...row},one.events[0],one.events[1]]) assert.equal(await a.location(e),null);

        const absent=change=>{
            const view=structuredClone(one);
            change(view,view.pendingSites[0]);
            assert.equal(pendingLookup(view,project),undefined);
        };
        for (const [key,value] of Object.entries({file:'other/Desk.gv',method:'Other.main',slot:5,
            occurrence:2,provider:'host.Other.Supplier',start:-1,length:17,line:8,column:43,endColumn:57,endLine:10}))
            absent((_,site)=>{(key in site ? site : site.outer)[key]=value;});
        for (const change of [v=>{delete v.pendingSites;},v=>{v.stage='draining';},v=>{v.truncated=true;},
            v=>{v.finished=true;},v=>{v.calls=2;},v=>{v.writes=1;},v=>{v.events[0].slot++;},
            v=>{v.events[1].provider='host.Desk.Other';},v=>{v.events[2].phase='settled';},
            v=>{v.events.push(v.events[2]);}]) absent(change);

        // Hold a disk check past cancellation, even though the bytes still match.
        let resume;
        project.check=()=>new Promise(resolve=>{resume=resolve;});
        const late=a.location(row);
        const draining=await a.cancel();
        resume();
        assert.equal(await late,null);
        assert.equal(await a.location(row),null);
        assert.equal(await a.location(draining.events[2]),null);
        assert.equal((await a.drain()).stage,'canceled');
        assert.deepEqual(await b.location(peer),at);
        const result=await b.release();
        assert.equal(result.result,'1270');
        assert.equal(await b.location(peer),null);
        assert.equal(await b.location(result.events[2]),null);
    } finally { await a.close('stop'); await b.close('stop'); }
    model.cleaned();

    // The compiler assigns slots by the expanded plan. Occurrences follow demand
    // order. Equal source text alone says nothing about which one is waiting.
    const order='Order.gv';
    const file=path.join(desk,order);
    for (const [version,slots,lines,result] of [
        [null,[4,10],[12,13],'1270'],['flipped',[10,4],[13,12],'1270'],
        ['identical',[4,9],[12,13],'2540'],['shared',[4],[12],'2540']
    ]) {
        if (version) {
            fs.writeFileSync(file,variants[version]);
            fs.copyFileSync(path.join(dir,version+'.json'),file+'.binding.json');
        }
        const m=mock(desk,0,{
            sources:[order],recordEntries:[],versions:[{pins}],
            files:Object.fromEntries(['','.json','.reads.json','.binding.json'].map(ext=>[order+ext,true]))
        });
        const guard=await m.start();
        const run=session(guard);
        try {
            const held=await run.start(), rows=held.events.filter(e=>e.phase==='pending');
            assert.deepEqual(rows.map(e=>e.slot),slots);
            const check=guard.check;
            let checks=0;
            guard.check=async()=>{ checks++; await check(); };
            const resolved=await Promise.all(rows.map(e=>run.location(e)));
            assert.equal(checks,1);
            for (const [i,line] of lines.entries()) {
                assert.deepEqual(resolved[i],{uri:m.doc.uri,line,column:line===12?17:18,
                    endLine:line,endColumn:line===12?30:version==='identical'?31:26,
                    inside:{read:'Supplier',helper:'Quote',line:8,column:40,endLine:8,endColumn:56}});
                assert.equal(await run.location({...rows[i]}),null);
            }
            assert.deepEqual(await run.location(rows[0]),resolved[0]);
            assert.equal(checks,2);
            if (rows.length===2) {
                // Invalid or ambiguous evidence for either peer retires the whole map.
                for (const invalidate of [
                    v=>v.pendingSites.reverse(),v=>v.pendingSites.pop(),v=>{v.pendingSites[1].inside=null;},
                    v=>{delete v.pendingSites[0].inside;},
                    v=>{v.pendingSites[1].inside.method='Else.Quote';},
                    v=>{v.pendingSites[1].inside.method='Desk.main';},
                    v=>{v.pendingSites[0].inside.file='Copy.gv';},
                    v=>{v.pendingSites[0].inside.endColumn--;},
                    v=>{v.pendingSites[1].outer=v.pendingSites[0].outer;},
                    v=>{v.pendingSites[1].slot=slots[0]; for (const e of v.events.slice(3)) e.slot=slots[0];}
                ]) {
                    const copy=structuredClone(held);
                    invalidate(copy);
                    assert.equal(pendingLookup(copy,guard),undefined);
                }
            }
            const end=await run.release();
            assert.equal(end.result,result);
            assert.equal(end.pendingSites,undefined);
            for (const row of rows) assert.equal(await run.location(row),null);
        } finally { await run.close('stop'); }
        m.cleaned();
    }
}

(async()=>{
    const tmp = path.resolve(__dirname,'../../../tmp');
    fs.mkdirSync(tmp,{recursive:true});
    const dir = fs.mkdtempSync(path.join(tmp,'read-table.'));
    try { await test(dir); await supplier(dir); }
    finally { profiles.clearPackage(); profiles.projects.clear(); fs.rmSync(dir,{recursive:true,force:true}); }
    console.log('PASS local read table, explicit approval, input bounds, stale and malformed reviews');
})().catch(error=>{console.error(error);process.exitCode=1;});
