// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

// Match Fulfillment/check.py. Only the CLI reads the temporary files.
// The language server receives open buffers, sibling manifests and explicit pins.
function fixture() {
    const root = path.resolve(__dirname,'../..');
    const cwd = fs.mkdtempSync(path.join(os.tmpdir(),'give-fulfillment-'));
    try {
        function stage(source) {
            const name = path.basename(source);
            const text = fs.readFileSync(path.join(root,source),'utf8');
            const manifest = JSON.stringify({schema:'give.project.v3',source:name});
            fs.writeFileSync(path.join(cwd,name),text);
            fs.writeFileSync(path.join(cwd,name+'.json'),manifest);
            return {name,text,manifest};
        }
        function pack(namespace,file,...dependencies) {
            const cli = path.join(root,'Library/bin/Release/net10.0/Monad.Library.dll');
            const bytes = execFileSync('dotnet',[cli,'pack',...dependencies,namespace,file.name],{cwd});
            assert.deepEqual(JSON.parse(bytes).sources,[file.text]);
            const sha256 = createHash('sha256').update(bytes).digest('hex');
            fs.writeFileSync(path.join(cwd,namespace+'.json'),bytes);
            return {pin:{sha256,bytes:bytes.toString('base64')},
                view:{text:file.text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'}}};
        }
        const endian = stage('TypesBcl/Binary/Endian.gv');
        const orders = stage('Fulfillment/Orders.gv');
        const api = stage('Fulfillment/Api.gv');
        const binary = pack('Give.Binary',endian);
        const library = pack('Fulfillment.Orders',orders,'--module','Give.Binary.json',binary.pin.sha256);
        const revised = {...endian,text:'// different dependency\n'+endian.text};
        fs.writeFileSync(path.join(cwd,revised.name),revised.text);
        const changed = pack('Give.Binary',revised);
        return {files:[endian,orders,api],binary,library,changed};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports = async function fulfillment({session,updates,open,change,query,send,at}) {
    const {files,binary,library,changed} = fixture();
    const latest = new Map();
    const note = e => latest.set(e.uri,e.diagnostics);
    const versions = docs => docs.map(f=>({...f.doc}));
    const bind = (docs,modules=[]) => send('givePackage',{textDocuments:versions(docs),library:{modules,recordEntries:[]}});
    const plan = (id,textDocuments) => send('givePackagePlan',{id,textDocuments});
    const hints = async (f,key) => Object.fromEntries((await query('completion',f,key)).map(c=>[c.label,c.detail]));
    async function target(f,key,owner,declaration,name) {
        assert.deepEqual(await query('definition',f,key),{uri:owner.doc.uri,range:{
            start:at(owner,declaration),end:at(owner,declaration,name.length)}},key);
    }
    const sku = 'sku);\n    var price'; // Skip the parameter of Available.
    const refs = (file,key,includeDeclaration=true) => session.sendRequest('textDocument/references',{
        textDocument:file.doc,position:at(file,key),context:{includeDeclaration}});
    async function linked(owner,decl,name,uses) {
        const site = ([f,key]) => ({uri:f.doc.uri,range:{start:at(f,key),end:at(f,key,name.length)}});
        const declaration = site([owner,decl]);
        const locations = uses.map(site);
        for (const [f,key] of uses) assert.deepEqual(await query('definition',f,key),declaration,key);
        // Module locations are read-only links, not open package documents.
        const queries = owner.doc.uri.startsWith('give-module:') ? uses : [[owner,decl],...uses];
        for (const [f,key] of queries) {
            assert.deepEqual(await refs(f,key),[declaration,...locations],key);
            assert.deepEqual(await refs(f,key,false),locations,key);
        }
    }
    async function consumer(api,owner,sibling) {
        await linked(owner,'sku; int units','sku',[[api,sku],[api,'sku);\n    var charge'],
            [api,'sku, order.units'],[sibling,'sku + item']]);
        await linked(owner,'units; }','units',[[api,'units, stock'],[api,'units, charge'],[sibling,'units + bin']]);
        await linked(owner,'ReadOrder(bytes','ReadOrder',[[api,'ReadOrder(frame)'],
            [api,'ReadOrder(frame);\n    return'],[sibling,'ReadOrder(frame)']]);
        await linked(sibling,'sku; int units','sku',[[sibling,'sku + bin']]);
        await target(api,'Charge(order',owner,'Charge(int','Charge');
        await target(api,'id, order',owner,'id; int sku','id');
        assert.equal((await query('hover',api,sku)).contents.value,'Give · int Order.sku');
        assert.deepEqual(await hints(api,sku),{id:'long · Order field',sku:'int · Order field',units:'int · Order field'});
        const calls = await hints(api,'Charge(order');
        assert.equal(calls.Charge,'int Charge(int units, int stock, int price)');
        assert.equal(calls.ReadOrder,'Order ReadOrder(bytes frame)');
        assert(!calls.Minimum && !calls.Subtotal && !calls.CheckedOrder && !calls.Read16BE);
        assert.deepEqual(latest.get(api.doc.uri),[]);
    }

    updates.on('update',note);
    try {
        const docs = [];
        for (const {name,text,manifest} of files) {
            const f = await open('fulfillment/'+name,text);
            await send('giveProject',{textDocument:f.doc,manifest});
            docs.push(f);
        }
        const [endian,orders,api] = docs;
        const sibling = await open('fulfillment/Count.gv',`namespace Fulfillment.Api;
private record Bin { int sku; int units; }
public int CountUnits(bytes frame) {
    var item = ReadOrder(frame);
    var bin = Bin(1,2);
    return item.sku + item.units + bin.sku + bin.units;
}`);
        docs.push(sibling);
        const source = await bind(docs);
        assert(source.valid);
        await target(orders,'Read16BE(frame',endian,'Read16BE(bytes','Read16BE');
        await consumer(api,orders,sibling);
        // Binding the package must not grant providers to Submit.
        const first = versions(docs);
        await assert.rejects(plan(source.id,first),e=>e.code===-32602 && /external host bindings/.test(e.message));

        // A transitive error belongs to Orders, but Api must also lose its stale links.
        const binarySource = endian.text;
        await change(endian,binarySource.replace('public int Read16BE','private int Read16BE'));
        assert.equal(await query('definition',api,'ReadOrder(frame)'),null);
        assert.deepEqual(await refs(api,sku),[]);
        assert.deepEqual(await refs(orders,'sku; int units',false),[]);
        assert(latest.get(orders.doc.uri).some(d=>d.code==='MS5106' && d.message.includes('Read16BE')));
        await change(endian,'// moved\r\n'+binarySource);
        await target(orders,'Read16BE(frame',endian,'Read16BE(bytes','Read16BE');
        assert.deepEqual(latest.get(orders.doc.uri),[]);
        await consumer(api,orders,sibling);

        const before = versions(docs);
        const original = orders.text;
        await change(orders,original.replace('public int Charge','private int Charge'));
        await assert.rejects(plan(source.id,before),e=>e.code===-32801);
        await assert.rejects(plan(source.id,versions(docs)),e=>e.code===-32602 && /diagnostics/.test(e.message));
        assert(latest.get(api.doc.uri).some(d=>d.code==='MS5106' && d.message.includes('Charge')));
        assert.equal(await query('definition',api,'Charge(order'),null);
        assert.equal(await query('hover',api,sku),null);
        assert.deepEqual(await hints(api,sku),{});
        await change(orders,'// moved 🎸\r\n'+original);
        await change(orders,'',true);
        await consumer(api,orders,sibling);

        await change(orders,original.replace('int sku;', 'int ;'));
        assert.equal(await query('definition',api,sku),null);
        assert.deepEqual(await refs(sibling,'units + bin'),[]);
        await change(orders,original.replace('public record Order','private record Order'));
        assert.equal(await query('definition',api,sku),null);
        assert.deepEqual(await refs(api,sku),[]);
        await change(orders,'// restored 🎸\r\n'+original);

        // A pinned declaration must not target the shifted, still-open source.
        const mixed = await bind([orders,api,sibling],[binary.pin]);
        assert(mixed.valid);
        await target(orders,'Read16BE(frame',binary.view,'Read16BE(bytes','Read16BE');
        await consumer(api,orders,sibling);
        const pins = [library.pin,binary.pin];
        const sealed = await bind([api,sibling],pins);
        assert(sealed.valid);
        await assert.rejects(plan(source.id,versions(docs)),e=>e.code===-32801);
        await consumer(api,library.view,sibling);
        await assert.rejects(bind([api,sibling],[library.pin,{...binary.pin,sha256:'0'.repeat(64)}]),e=>e.code===-32602);
        assert.notEqual(changed.pin.sha256,binary.pin.sha256);
        await assert.rejects(bind([api,sibling],[library.pin,changed.pin]),e=>e.code===-32602);
        // Rejected selections do not replace the last authenticated package.
        await consumer(api,library.view,sibling);
        await send('givePackage',{textDocuments:[]});
        await assert.rejects(bind([api,sibling],[library.pin,changed.pin]),e=>e.code===-32602);
        assert.equal(await query('definition',api,sku),null);
        assert.deepEqual(await refs(api,sku),[]);
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS Fulfillment owner-specific references, stale versions, shifted repair and pinned navigation');
};
