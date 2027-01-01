// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async (session, updates) => {
    const sources = new Map();
    const published = new Map();
    const save = entry => published.set(entry.uri, entry);
    const folder = path.resolve(__dirname, '../../../examples/access');
    function position(text, part, delta = 0) {
        const start = text.indexOf(part);
        assert(start >= 0, part);
        const lines = text.slice(0,start + delta).split(/\r\n|\r|\n/);
        return {line:lines.length-1, character:lines.at(-1).length};
    }
    function ask(method, name, part, delta) {
        const {doc,text} = sources.get(name);
        return session.sendRequest('textDocument/'+method, {textDocument:doc,position:position(text,part,delta)});
    }
    async function target(name, part, other, declaration, delta) {
        const {doc,text} = sources.get(other);
        const found = await ask('definition',name,part,1);
        assert.equal(found?.uri,doc.uri);
        assert.deepEqual(found.range.start,position(text,declaration,delta));
    }
    async function change(name, text) {
        const file = sources.get(name);
        file.doc.version++;
        file.text = text;
        await session.sendNotification('textDocument/didChange',{textDocument:file.doc,contentChanges:[{text}]});
    }
    async function bind(ok) {
        const textDocuments = Array.from(sources.values(), file => file.doc);
        const result = await session.sendRequest('monadsharp/givePackage',{textDocuments});
        assert.equal(result.valid,ok,JSON.stringify([...published.values()]));
        if (ok) assert.equal(result.entries,2);
    }
    updates.on('update',save);
    try {
        for (const name of ['Tags','Rates','Checkout']) {
            const text = fs.readFileSync(path.join(folder,name+'.gv'),'utf8');
            const doc = {uri:'file:///offline/access/'+name+'.gv',version:1};
            sources.set(name,{doc,text});
            await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,text,languageId:'monadsharp'}});
        }
        await bind(true);
        const client = sources.get('Checkout').text;
        const tags = sources.get('Tags').text;
        await target('Checkout','Saving()','Tags','Credit Saving()',7);
        await target('Checkout','Tax(cents)','Rates','int Tax(',4);
        await target('Tags','Tenths());','Tags','int Tenths()',4);
        const labels = async (name, part) => (await ask('completion',name,part,0)).map(x=>x.label).sort();
        assert.deepEqual(await labels('Checkout','Saving()'),['Original','Sale','Saving','cents']);
        assert((await labels('Tags','Tenths());')).includes('Tenths'));
        assert.match((await ask('hover','Checkout','Saving()',2)).contents.value,/Credit Saving\(\)/);
        const globals = await labels('Checkout','Tax(cents)');
        assert(globals.includes('Tax') && !globals.includes('Nonnegative'));
        // Private implementation details stay hidden even with a free function of the same name.
        await change('Checkout',client.replace('tag.Saving()','tag.Tenths()')+'\nint Tenths(){return 1;}\n');
        await bind(false);
        for (const method of ['definition','hover','signatureHelp'])
            assert.equal(await ask(method,'Checkout','tag.Tenths()',method==='signatureHelp'?11:5),null);
        await change('Checkout',client);
        await bind(true);
        await change('Tags',tags.replace('internal operation Credit','private operation Credit'));
        await bind(false);
        assert(published.get(sources.get('Checkout').doc.uri).diagnostics.some(d=>d.code==='GV2011'));
        await change('Tags',tags);
        await bind(true);
        await target('Checkout','Saving()','Tags','Credit Saving()',7);
        // Move the validator. Only the file changes, the scope stays Prices.
        const rates = sources.get('Rates').text;
        const at = tags.indexOf('private bool Nonnegative');
        await change('Tags',tags.slice(0,at));
        await change('Rates',rates+'\n'+tags.slice(at));
        await bind(true);
        await target('Tags','Nonnegative;', 'Rates','bool Nonnegative(',5);
        console.log('PASS package visibility, private selectors, moved validator and incremental repair');
    } finally {
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        for (const {doc} of sources.values()) await session.sendNotification('textDocument/didClose',{textDocument:doc});
        updates.off('update', save);
    }
};
