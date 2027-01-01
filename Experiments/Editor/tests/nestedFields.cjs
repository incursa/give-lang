// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async function nestedFields({session, updates, open, change, query, send, at}) {
    const file = name => open(name+'.gv', fs.readFileSync(
        path.resolve(__dirname,'../../CollectionContracts',name+'.gv'),'utf8'));
    const labels = await file('LabelBatch');
    const audit = await file('StockHistory');
    const cards = await file('BinCard');
    const other = await open('Unrelated.gv','namespace Other; private record Lookup<T>{T value;} '+
        'private record Entry{Lookup<int> own;} public int Get(int n){var item=Entry(Lookup<int>(n));'+
        'var found=item.own;return found.value;}');
    const docs = [labels,audit,cards,other].map(f => f.doc);
    const hover = async (f,key) => (await query('hover',f,key))?.contents.value;
    const refs = (f,key) => session.sendRequest('textDocument/references',
        {textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}});
    const hints = async (f,key) => Object.fromEntries((await query('completion',f,key)).map(i=>[i.label,i.detail]));
    const site = (f,key,n) => ({uri:f.doc.uri,range:{start:at(f,key),end:at(f,key,n)}});
    async function link(f,key,owner,decl,name) {
        const target = site(owner,decl,name.length);
        assert.deepEqual(await query('definition',f,key),target,key);
        const uses = await refs(owner,decl);
        assert.deepEqual(await refs(f,key),uses,key);
        assert.deepEqual(uses.filter(x=>x.uri===f.doc.uri && x.range.start.line===at(f,key).line &&
            x.range.start.character===at(f,key).character),[site(f,key,name.length)],key);
    }
    async function checked() {
        await link(audit,'Lookup<int>',labels,'Lookup<T>','Lookup');
        await link(cards,'Batch<T>',labels,'Batch<T>','Batch');
        await link(cards,'T> rows',cards,'T> { Batch','T');
        assert.equal(await hover(audit,'Lookup<int>'),'Give · record Lookup<int> · closed');
        assert.equal(await hover(audit,'Lookup<string>'),'Give · record Lookup<string> · closed');
        assert.equal(await hover(cards,'Batch<T>'),'Give · record Batch<T> · open');
        assert.equal(await hover(audit,'stock;'),'Give · Lookup<int> Snapshot.stock');
        assert.equal(await hover(cards,'rows, key'),'Give · Batch<T> Index<T>.rows');
        assert.equal(await hover(cards,'match;\n    var label'),'Give · Lookup<int> Cell<int>.match');
        assert.equal(await hover(cards,'value}'),'Give · int Lookup<int>.value');
        await link(cards,'value}',labels,'value;','value');
    }
    const issues = new Map();
    const note = e => issues.set(e.uri,e.diagnostics);
    updates.on('update',note);
    try {
        const pkg = await send('givePackage',{textDocuments:docs,library:{modules:[],recordEntries:[]}});
        assert(pkg.valid);
        await checked();
        await link(other,'Lookup<int> own',other,'Lookup<T>','Lookup');
        assert(!(await refs(labels,'Lookup<T>')).some(x=>x.uri===other.doc.uri));
        const options = await hints(cards,'Batch<T>');
        assert.equal(options.Batch,'record Batch<T>');
        assert(!options.Index && !options.int && !options.T);
        assert.equal((await hints(audit,'Lookup<int>')).Lookup,'record Lookup<int>');
        assert.deepEqual(await hints(cards,'value}'),{found:'bool · Lookup<int> field',value:'int · Lookup<int> field'});

        const original = cards.text;
        await change(cards,original.replace('var countCell','var held=quantities.rows; var leaked=held.keys; var countCell'));
        assert.equal(await query('definition',cards,'keys;'),null);
        assert(issues.get(cards.doc.uri).some(d=>d.code==='GV2090'));
        assert.deepEqual(await hints(cards,'keys;'),{});
        assert.deepEqual(await refs(cards,'keys;'),[]);
        assert(!(await hints(cards,'Batch<T>')).Batch);
        assert.equal(await query('definition',audit,'Lookup<int>'),null);
        await change(cards,original);

        const source = labels.text;
        await change(labels,source.replace('T value;','private T value;'));
        assert.equal(await hover(cards,'value}'),undefined);
        assert.deepEqual(await refs(audit,'Lookup<int>'),[]);
        await change(labels,'// shifted 🎸\r\n'+source);
        await change(labels,'',true);
        await checked();
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS nested field types, imported and local owners, private projections and unsaved repair');
};
