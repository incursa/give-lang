// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function snapshots({session, updates, open, change, query, at}) {
    const latest = new Map();
    const note = event => latest.set(event.uri, event);
    const request = (method, textDocument, position) => session.sendRequest('textDocument/' + method,
        {textDocument, position, context:{includeDeclaration:true}, newName:'charge'});
    const range = (file, key, length) => ({start:at(file,key), end:at(file,key,length)});
    const edit = (file, contentChanges) => {
        file.doc.version++;
        return session.sendNotification('textDocument/didChange', {textDocument:file.doc, contentChanges});
    };
    updates.on('update',note);
    try {
        const original = 'int main(int n){var price=n;return price;}';
        const file = await open('Snapshot.gv',original);
        const stale = {...file.doc};
        await change(file,original.replaceAll('price','amount'));
        for (const method of ['hover','definition','references','signatureHelp','completion','documentHighlight',
            'semanticTokens/full','documentSymbol','prepareRename','rename']) {
            await assert.rejects(request(method,stale,at(file,'amount;')),e => e.code === -32801,method);
        }
        // An ordinary LSP identifier carries only the URI.
        assert.equal((await request('hover',{uri:file.doc.uri},at(file,'amount;'))).contents.value,'int amount');

        // Later edits address the text produced by earlier ones in this batch.
        const header = '// 🎸\r\n';
        const first = header + original;
        const second = first.replace('price=', 'charge=');
        const final = second.replace('price;', 'charge;');
        await edit(file,[
            {text:original},
            {range:range({text:original},'int main',0),text:header},
            {range:range({text:first},'price=',5),rangeLength:5,text:'charge'},
            {range:range({text:second},'price;',5),text:'charge'}
        ]);
        file.text = final;
        const expected = {uri:file.doc.uri,range:range(file,'charge=',6)};
        assert.deepEqual(await query('definition',file,'charge;'),expected);
        assert.deepEqual(latest.get(file.doc.uri),{...file.doc,diagnostics:[]});
        const saved = {...file.doc};
        const fresh = await open('Fresh.gv',final);
        for (const method of ['hover','documentHighlight','semanticTokens/full','prepareRename']) {
            assert.deepEqual(await query(method,file,'charge;'),await query(method,fresh,'charge;'),method);
        }
        const broken = final.replace('charge;', 'unknown;');
        await edit(file,[{range:range(file,'charge;',6),text:'unknown'}]);
        file.text = broken;
        assert.equal(await query('prepareRename',file,'charge='),null);
        const report = latest.get(file.doc.uri);
        assert.equal(report.version,file.doc.version);
        assert.deepEqual(report.diagnostics[0].range,range(file,'unknown;',7));
        await change(fresh,broken);
        assert.equal(await query('definition',fresh,'unknown;'),null);
        assert.deepEqual(latest.get(fresh.doc.uri).diagnostics,report.diagnostics);
        await assert.rejects(request('rename',saved,at(file,'charge=')),e => e.code === -32801);
        await change(file,final);
        await change(file,broken,true);
        assert.deepEqual(await query('definition',file,'charge;'),expected);
        assert.deepEqual(latest.get(file.doc.uri),{...file.doc,diagnostics:[]});

        // A malformed later edit must not publish the earlier partial text.
        await session.sendNotification('textDocument/didChange',{textDocument:{...file.doc,version:file.doc.version+1},
            contentChanges:[{text:original},{range:range({text:original},'price=',5),rangeLength:4,text:'wrong'}]});
        assert.deepEqual(await query('definition',file,'charge;'),expected);
        assert.deepEqual(latest.get(file.doc.uri),{...file.doc,diagnostics:[]});
        const shadow = 'record Row{int cost; } int main(int n){var cost=n;var row=Row(cost);return row.cost+cost;}';
        await change(file,shadow);
        const target = await request('rename',file.doc,at(file,'cost=n'));
        const uses = ['cost=n','cost);','cost;}'];
        assert.deepEqual(target.documentChanges,[{textDocument:file.doc,
            edits:uses.map(key=>({range:range(file,key,4),newText:'charge'}))}]);
        assert.deepEqual(await query('definition',file,'cost+'),{uri:file.doc.uri,range:range(file,'cost; }',4)});
        assert.equal(await query('prepareRename',file,'cost+'),null);
        await assert.rejects(request('rename',file.doc,at(file,'cost+')),e=>e.code===-32803);
        const renamed = shadow.replace('var cost=n','var charge=n').replace('Row(cost)','Row(charge)').replace('+cost;', '+charge;');
        await change(file,renamed);
        assert.deepEqual(await query('definition',file,'charge;'),{uri:file.doc.uri,range:range(file,'charge=',6)});
        assert.deepEqual(await query('definition',file,'cost+'),{uri:file.doc.uri,range:range(file,'cost; }',4)});
        console.log('PASS versioned queries, sequential UTF-16 range edits, fresh binding, diagnostics and undo');
    } finally {
        updates.off('update',note);
    }
};
