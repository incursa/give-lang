// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {execFileSync} = require('node:child_process');
const {appPaths} = require('../client/extension');
const profiles = require('../client/profile');
const project = require('../client/localRequestProject');
const catalog = require('../client/localRequests.json');
const order = catalog.find(h=>h.entry==='Fulfillment.Api.Submit');
const counter = catalog.find(h=>h.entry==='Counter.Quote');
const expected = {...order.files,...order.versions[0].pins};
const root = path.resolve(__dirname,'../../..');

// Use the actual two source buffers, exact manifest bytes and both real modules.
function fixture(dir, extension=path.resolve(__dirname,'../client')) {
    const cli = path.join(extension,'server/tools/Monad.Library.dll');
    function stage(source) {
        const name = path.basename(source);
        fs.copyFileSync(path.join(root,'Experiments',source),path.join(dir,name));
        fs.writeFileSync(path.join(dir,name+'.json'),'{"schema": "give.project.v3", "source": "'+name+'"}');
    }
    stage('Fulfillment/Api.gv');
    stage('Fulfillment/Gateway.gv');
    stage('TypesBcl/Binary/Endian.gv');
    stage('Fulfillment/Orders.gv');
    const pack = (name,...args) => fs.writeFileSync(path.join(dir,name),
        execFileSync('dotnet',[cli,'pack',...args],{cwd:dir}));
    pack('binary.json','Give.Binary','Endian.gv');
    pack('orders.json','--module','binary.json',expected['binary.json'],'Fulfillment.Orders','Orders.gv');
}

function quoteFixture(dir,extension=path.resolve(__dirname,'../client'),revision=0) {
    const cli = path.join(extension,'server/tools/Monad.Library.dll');
    function stage(name,sub='') {
        for (const suffix of ['','.json']) fs.copyFileSync(
            path.join(root,'Experiments/ShippingQuote',sub,name+suffix),path.join(dir,name+suffix));
    }
    stage('Counter.gv');
    stage('Weight.gv', revision ? 'edited' : '');
    fs.writeFileSync(path.join(dir,'weight.json'),
        execFileSync('dotnet',[cli,'pack','Shipping','Weight.gv'],{cwd:dir}));
}

class Uri {
    static file(fsPath) { return {scheme:'file',fsPath}; }
}
class RelativePattern {
    constructor(base,pattern) { this.baseUri=base; this.pattern=pattern; }
}

function mock(dir,revision,registration = revision == null ? order : counter) {
    const pins = registration.versions[revision ?? 0].pins;
    const listeners = new Map();
    const on = name => handler => {
        const set = listeners.get(name) ?? new Set();
        set.add(handler);
        listeners.set(name,set);
        return {dispose() { set.delete(handler); if (!set.size) listeners.delete(name); }};
    };
    const emit = (name,event) => { for (const fn of listeners.get(name) ?? []) fn(event); };
    const uri = name => Uri.file(path.join(dir,name));
    const buffer = name => {
        const text = fs.readFileSync(uri(name).fsPath,'utf8');
        return {uri:uri(name),getText:()=>text,version:1,languageId:'monadsharp',isDirty:false,isClosed:false};
    };
    profiles.clearPackage();
    profiles.projects.clear();
    const docs = registration.sources.map(buffer), [doc,other] = docs;
    for (const file of docs.slice().reverse()) {
        profiles.members.add(file);
        profiles.projects.set(file,fs.readFileSync(file.uri.fsPath+'.json','utf8'));
    }
    const binding = profiles.binding = {id:'held',recordEntries:[...registration.recordEntries],
        pins:Object.keys(pins).reverse().map(name=>({uri:uri(name),sha256:pins[name]}))};
    let watchers=0,stale=0;
    const workspace = {
        isTrusted:true,textDocuments:docs,getWorkspaceFolder:()=>({uri:Uri.file(root)}),
        onDidChangeWorkspaceFolders:on('folders'),onDidOpenTextDocument:on('open'),
        onDidCloseTextDocument:on('close'),onDidChangeTextDocument:on('edit'),
        createFileSystemWatcher(pattern) {
            assert.deepEqual(pattern.baseUri,Uri.file(dir));
            assert.deepEqual(pattern.pattern.slice(1,-1).split(',').sort(),
                Object.keys({...registration.files,...pins}).sort());
            watchers++;
            return {onDidChange:on('write'),onDidCreate:on('create'),onDidDelete:on('delete'),dispose:()=>watchers--};
        }
    };
    const api = {workspace,env:{},Uri,RelativePattern};
    const context = {extensionPath:path.join(root,'Experiments/Editor/client')};
    const client = {state:2,onDidChangeState:on('state')};
    const update = {onDidChange:on('profile')};
    const start = (paths=appPaths,source=doc) => project(api,context,client,update,2,paths,source,()=>stale++);
    const cleaned = () => { assert.equal(watchers,0); assert.equal(listeners.size,0); };
    return {api,workspace,doc,other,binding,client,buffer,start,cleaned,emit,uri,context,update,count:()=>stale};
}

async function test(dir) {
    const files = ['Api.gv','Api.gv.json','Gateway.gv','Gateway.gv.json','binary.json','orders.json'];
    const m = mock(dir);
    const guard = await m.start();
    assert.equal(guard.doc,m.doc);
    assert.deepEqual(guard.files,Object.fromEntries(files.map(name=>
        [name,fs.readFileSync(path.join(dir,name),'base64')])));
    assert(Object.isFrozen(guard.files));
    m.emit('profile');
    m.emit('write',m.uri('application.json'));
    m.emit('edit',{document:m.buffer('Orders.gv'),contentChanges:[{}]});
    m.emit('close',m.buffer('Endian.gv'));
    await guard.check();
    guard.dispose();
    guard.dispose();
    await assert.rejects(guard.check());
    assert.equal(m.count(),0);
    m.cleaned();

    const wrong=mock(dir);
    await assert.rejects(wrong.start(appPaths,wrong.other));
    await assert.rejects(wrong.start(async (...args) => {
        const result=await appPaths(...args);
        return args[2]===wrong.other ? {...result,cwd:dir} : result;
    }));
    wrong.cleaned();

    for (const modify of [
        x=>x.workspace.isTrusted=false, x=>x.api.env.remoteName='ssh', x=>x.client.state=1,
        x=>x.doc.uri.authority='remote', x=>x.other.isClosed=true, x=>profiles.members.delete(x.other),
        x=>profiles.members.add(x.buffer('Orders.gv')), x=>profiles.projects.delete(x.doc),
        x=>profiles.projects.set(x.other,'{}'), x=>profiles.clearPackage(),
        x=>x.binding.recordEntries=undefined, x=>x.binding.recordEntries=[], x=>x.binding.recordEntries.push('Other'),
        x=>x.binding.recordEntries[0]='Fulfillment.Api.Submit', x=>x.binding.pins.pop(),
        x=>x.binding.pins[0]=x.binding.pins[1], x=>x.binding.pins[1].sha256='0'.repeat(64),
        x=>x.binding.pins[1].uri=x.uri('elsewhere/binary.json'), x=>x.other.getText=()=>'different'
    ]) {
        const x=mock(dir);
        modify(x);
        await assert.rejects(x.start(),String(modify));
        x.cleaned();
    }
    for (const name of files) {
        const x=mock(dir);
        const open=x.workspace.textDocuments.find(d=>d.uri.fsPath===x.uri(name).fsPath) ?? x.buffer(name);
        if (!x.workspace.textDocuments.includes(open)) x.workspace.textDocuments.push(open);
        open.isDirty=true;
        await assert.rejects(x.start(),name);
        x.cleaned();
    }
    for (const event of [
        x=>x.emit('write',x.uri('Gateway.gv')),x=>x.emit('create',x.uri('binary.json')),
        x=>x.emit('delete',x.uri('Api.gv.json')),x=>x.emit('close',x.other),
        x=>x.emit('folders'), x=>x.emit('state',{newState:1}),
        x=>x.emit('edit',{document:x.doc,contentChanges:[{}]}),
        x=>{ const file=x.buffer('orders.json');file.isDirty=true;x.workspace.textDocuments.push(file);x.emit('open',file); },
        x=>{ profiles.binding={...x.binding};x.emit('profile');profiles.binding=x.binding; },
        x=>{ profiles.clearPackage();x.emit('profile'); }
    ]) {
        const x=mock(dir), active=await x.start();
        event(x);
        assert.equal(x.count(),1,String(event));
        x.emit('close',x.doc);
        await assert.rejects(active.check());
        active.dispose();
        assert.equal(x.count(),1);
        x.cleaned();
    }
    for (const mutate of [x=>x.other.version++, x=>x.doc.isDirty=true, x=>x.binding.id='other',
        x=>x.workspace.isTrusted=false, x=>x.client.state=0, x=>x.binding.recordEntries.pop()]) {
        const x=mock(dir), active=await x.start();
        mutate(x);
        await assert.rejects(active.check());
        assert.equal(x.count(),1);
        x.cleaned();
    }
    // No watcher notification. Every check must independently verify all saved bytes.
    for (const name of files) {
        const x=mock(dir), active=await x.start(), file=x.uri(name).fsPath;
        const original=fs.readFileSync(file);
        fs.appendFileSync(file,' ');
        try { await assert.rejects(active.check()); }
        finally { fs.writeFileSync(file,original); }
        await assert.rejects(active.check());
        assert.equal(x.count(),1);
        x.cleaned();
    }
    const redirected=mock(dir);
    const pin=redirected.uri('orders.json').fsPath;
    fs.renameSync(pin,pin+'.original');
    try {
        fs.symlinkSync(pin+'.original',pin);
        await assert.rejects(redirected.start());
        redirected.cleaned();
    } finally { fs.rmSync(pin,{force:true}); fs.renameSync(pin+'.original',pin); }
    const switched=mock(dir);
    let alternate=false;
    const checkout=await switched.start(async(...args)=>{
        const result=await appPaths(...args);
        return alternate ? {...result,cwd:dir} : result;
    });
    alternate=true;
    await assert.rejects(checkout.check());
    assert.equal(switched.count(),1);
    switched.cleaned();

    const race=mock(dir);
    let armed=false;
    const active=await race.start(async(...args)=>{
        const result=await appPaths(...args);
        if (armed) race.emit('edit',{document:race.other,contentChanges:[{}]});
        return result;
    });
    armed=true;
    await assert.rejects(active.check());
    assert.equal(race.count(),1);
    race.cleaned();
    for (const revision of [0,1]) {
        quoteFixture(dir,undefined,revision);
        const ok=mock(dir,revision), guard=await ok.start();
        assert.equal(guard.registration,counter);
        assert.equal(guard.hashes['application.json'],counter.versions[revision].package);
        await guard.check();
        quoteFixture(dir,undefined,1-revision);
        await assert.rejects(guard.check(),/Unexpected weight/);
        quoteFixture(dir,undefined,revision);
        await assert.rejects(guard.check(),/no longer current/);
        ok.cleaned();
        const wrong=mock(dir,1-revision);
        await assert.rejects(wrong.start(),/Unexpected weight/);
        wrong.cleaned();
    }
    console.log('PASS exact quote registrations and both stale tariff directions');
    console.log('PASS Fulfillment saved project, checkout, six exact files, pins, sticky invalidation and listener cleanup');
}

function tableFixture(dir,extension=path.resolve(__dirname,'../client'),edited=false,program) {
    const tools=path.join(extension,'server/tools');
    const app=path.join(root,'Experiments/LibraryDesk');
    fs.mkdirSync(dir,{recursive:true});
    for (const file of ['Desk.gv','Desk.gv.json','Shelf.gv','Shelf.gv.json'])
        fs.copyFileSync(path.join(app,file),path.join(dir,file));
    const source=path.join(dir,'Desk.gv');
    if (program) fs.writeFileSync(source,program);
    const pin=path.join(dir,'shelf.json');
    const table=source+'.reads.json';
    const data=fs.readFileSync(path.join(app,'stock.json'),'utf8');
    fs.writeFileSync(table,edited ? data.replace('"value": 12','"value": 7') : data);
    const module=execFileSync('dotnet',[path.join(tools,'Monad.Library.dll'),'pack','Bookshop.Shelf',
        path.join(dir,'Shelf.gv')],{cwd:dir});
    fs.writeFileSync(pin,module);
    const hash=require('node:crypto').createHash('sha256').update(module).digest('hex');
    const saved=execFileSync('dotnet',[path.join(tools,'GiveLocalRequests.dll'),'--package','inspect',
        '--entry','Bookshop.Desk.Order','--module',pin,hash,'--table',table,source],{cwd:dir});
    fs.writeFileSync(source+'.binding.json',saved);
    return JSON.parse(saved);
}

function supplierFixture(dir,extension=path.resolve(__dirname,'../client')) {
    const bin=path.join(root,'examples/collections/inventory/bins');
    const work=path.join(dir,'Supply desk');
    const tool=(file,...args)=>execFileSync('dotnet',[path.join(extension,'server/tools',file+'.dll'),...args],
        {cwd:work});
    fs.mkdirSync(work);
    for (const file of ['Desk.gv','Desk.gv.json','Desk.gv.reads.json'])
        fs.copyFileSync(path.join(bin,'supply',file),path.join(work,file));
    const flags=[];
    for (const [name,library,file] of [
        ['map.json','FrozenCollections','../../FrozenDictionary.gv'],
        ['length.json','Length','../Length.gv'],
        ['bins.json','Locations','Locations.gv'],
        ['stock.json','Stock','frozen/Stock.gv']
    ]) {
        const wire=tool('Monad.Library','pack',...(library==='Stock' ? flags : []),library,path.join(bin,file));
        fs.writeFileSync(path.join(work,name),wire);
        flags.push('--module',name,require('node:crypto').createHash('sha256').update(wire).digest('hex'));
    }
    const inspect=(file='Desk.gv')=>tool('GiveLocalRequests','--package','inspect','--entry','Desk.main',
        ...flags,'--table',file+'.reads.json',file);
    const source=path.join(work,'Desk.gv');
    const original=fs.readFileSync(source,'utf8');
    const before=inspect();
    fs.writeFileSync(source+'.binding.json',before);
    fs.writeFileSync(source,original.replace('arrived = false','arrived = true'));
    const after=inspect();
    fs.writeFileSync(path.join(dir,'arrival.json'),after);
    fs.writeFileSync(source,original);
    const a=JSON.parse(before), b=JSON.parse(after);
    assert.deepEqual(a.identity.modules,b.identity.modules);
    assert.equal(a.identity.tableSha256,b.identity.tableSha256);
    assert.notEqual(a.grantSha256,b.grantSha256);
    assert.notEqual(a.identity.packageSha256,b.identity.packageSha256);

    const order=path.join(work,'Order.gv');
    const caller=fs.readFileSync(path.join(bin,'supply/order/Order.gv'),'utf8');
    fs.copyFileSync(path.join(bin,'supply/order/Order.gv.json'),order+'.json');
    fs.copyFileSync(source+'.reads.json',order+'.reads.json');
    const variants={
        flipped:caller.replace('first + second','second + first'),
        identical:caller.replace('Quote(8)','Quote(number)'),
        shared:caller.replace('Quote(8)','first')
    };
    for (const [version,body] of Object.entries(variants)) {
        fs.writeFileSync(order,body);
        fs.writeFileSync(path.join(dir,version+'.json'),inspect('Order.gv'));
    }
    fs.writeFileSync(order,caller);
    fs.writeFileSync(order+'.binding.json',inspect('Order.gv'));
    return variants;
}

function desktopFixtures(dir,extension) {
    fixture(dir,extension);
    for (const [index,name] of ['initial','edited'].entries()) {
        const folder=path.join(dir,name);
        fs.mkdirSync(folder);
        quoteFixture(folder,extension,index);
    }
    tableFixture(path.join(dir,'desk'),extension);
    tableFixture(path.join(dir,'changed'),extension,true);
    supplierFixture(dir,extension);
}

module.exports = {mock,fixture,quoteFixture,tableFixture,supplierFixture,desktopFixtures};
if (require.main === module) (async()=>{
    fs.mkdirSync(path.join(root,'tmp'),{recursive:true});
    const dir=fs.mkdtempSync(path.join(root,'tmp','fulfillment-guard.'));
    try { fixture(dir); await test(dir); }
    finally { profiles.clearPackage(); profiles.projects.clear(); fs.rmSync(dir,{recursive:true,force:true}); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
