// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function inferredPeers({session,updates,open,change,query,send,at}) {
    const source = 'namespace Kit; private T Id<T>(T x){return x;}';
    const caller = 'namespace Kit; public int Apply(int n){return Id(n);}';
    const helper = await open('InferredPeerLibrary.gv',source);
    const use = await open('InferredPeerCall.gv',caller);
    const docs = () => [helper.doc,use.doc];
    const bind = textDocuments => send('givePackage',{textDocuments,library:{modules:[],recordEntries:[]}});
    const site = (f,key) => ({uri:f.doc.uri,range:{start:at(f,key),end:at(f,key,2)}});
    const refs = (f,key) => session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}});
    const proposals = async f => (await query('completion',f,'Id(n)')).filter(p=>p.label==='Id');
    const issues = new Map();
    const note = event => issues.set(event.uri,event.diagnostics.map(d=>d.code));

    async function checked(param) {
        const name = 'Id(n)';
        const target = site(helper,'Id<T>');
        const call = site(use,name);
        const signature = 'int Id<int>(int '+param+')';
        const hover = await query('hover',use,name);
        assert.equal(hover?.contents.value,'Give · '+signature+' · inferred');
        assert.deepEqual(hover.range,call.range);
        assert.deepEqual(await query('definition',use,name),target);
        assert.deepEqual(await refs(use,name),[target,call]);
        assert.deepEqual(await refs(helper,'Id<T>'),[target,call]);
        const help = await query('signatureHelp',use,'n);');
        assert.equal(help.activeParameter,0);
        assert.equal(help.signatures[0].label,signature);
        const items = await proposals(use);
        assert.equal(items.length,1);
        assert.equal(items[0].detail,'T Id<T>(T '+param+')');
        assert.deepEqual(items[0].textEdit,{range:call.range,newText:'Id'});
        for (const doc of docs()) assert.deepEqual(issues.get(doc.uri),[]);
    }
    async function withdrawn(f) {
        assert.equal(await query('hover',f,'Id(n)'),null);
        assert.equal(await query('definition',f,'Id(n)'),null);
        assert.equal(await query('signatureHelp',f,'n);'),null);
        assert.deepEqual(await refs(f,'Id(n)'),[]);
        assert.deepEqual(await proposals(f),[]);
    }

    updates.on('update',note);
    try {
        const {valid,id} = await bind(docs());
        assert(valid);
        const plan = (textDocuments=docs()) => send('givePackagePlan',{id,textDocuments});
        await checked('x');
        const original = await plan();
        assert.deepEqual(original.entries,['Kit.Apply']);
        assert(original.bytes.length>0);
        const old = docs().map(d=>({...d}));
        await change(use,caller.replace('Id(n)','Id<int>(n)'));
        assert.deepEqual(await plan(),original);
        await assert.rejects(plan(old),e=>e.code===-32801);
        await change(use,'// caller 🎸\r\n'+caller);
        await checked('x');

        // The caller's version stays fixed while the declaration disappears,
        // changes shape or moves. A file-private product cannot cross files.
        const hidden = 'namespace Kit; private record Box<T>{T item;} private T Id<T>(Box<T> x){return x.item;}';
        for (const [broken,file,code] of [
            [source.replace('Id<T>','Other<T>'),use,'MS5106'],
            [source.replace('T x','T x,T y'),use,'GV2084'],
            [source.replace('return x','return missing'),helper,'GV2082'],
            [hidden,use,'GV2084']
        ]) {
            await change(helper,broken);
            await withdrawn(use);
            assert.deepEqual(issues.get(file.doc.uri),[code]);
            await assert.rejects(plan(),e=>e.code===-32602);
            await change(helper,'// moved 🎸\r\n'+source.replace('T x','T y').replace('return x','return y'));
            await change(helper,broken,true);
            await checked('y');
            assert.deepEqual(await plan(),original);
        }

        const client = 'namespace Buyer; import Kit; public int Show(int n){return Apply(n);}';
        const outer = await open('InferredPeerOutside.gv',client);
        assert((await bind([...docs(),outer.doc])).valid);
        const names = (await query('completion',outer,'Apply(n)')).map(p=>p.label);
        assert(names.includes('Apply') && !names.includes('Id'));
        await change(outer,client.replace('Apply(n)','Id(n)'));
        await withdrawn(outer);
        await withdrawn(use);
        assert.deepEqual(issues.get(outer.doc.uri),['MS5106']);
        await change(outer,client);
        await checked('y');
        console.log('PASS inferred peer navigation, signatures, visibility, stale edits and identical explicit plan');
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
};
