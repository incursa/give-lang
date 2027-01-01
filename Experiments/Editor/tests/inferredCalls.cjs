// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async function inferredCalls({session, updates, open, change, query, send, at}) {
    const source = [
        'namespace Ledger;',
        'private T Identity<T>(T x){return x;}',
        'private record Price{int cents;}',
        'private int CountRows<T>(T[] items){return Count(items);}',
        'public int main(int n){',
        '    var a=Identity(n);',
        '    Price p=Price(n);',
        '    var b=Identity /* 🎸 */ (p);',
        '    var c=Identity<int>(a);',
        '    return CountRows(Price[]());',
        '}'
    ].join('\r\n');
    const file = await open('Ledger.gv',source);
    const refs = key => session.sendRequest('textDocument/references',{
        textDocument:file.doc, position:at(file,key), context:{includeDeclaration:true}});
    const span = (key,name) => ({start:at(file,key),end:at(file,key,name.length)});
    const link = (key,name='Identity') => ({uri:file.doc.uri,range:span(key,name)});
    async function check(key,slot,signature) {
        const name = key.split(/[ (]/)[0];
        const hover = await query('hover',file,key);
        assert.equal(hover?.contents.value,'Give · '+signature+' · inferred',key);
        assert.equal((await query('signatureHelp',file,slot))?.signatures[0].label,signature,slot);
        assert.deepEqual(hover.range,span(key,name));
        assert.deepEqual(await query('definition',file,key),link(name+'<T>',name));
    }
    async function verify() {
        assert.equal((await query('hover',file,'a=')).contents.value,'int a');
        assert.equal((await query('hover',file,'b=')).contents.value,'Price b');
        await check('Identity(n)','n);','int Identity<int>(int x)');
        await check('Identity /*','p);','Price Identity<Price>(Price x)');
        // CountRows returns int for every argument. Its result cannot determine T.
        await check('CountRows(Price','Price[]','int CountRows<Price>(Price[] items)');
        assert.equal((await query('hover',file,'Identity<int>')).contents.value,'Give · int Identity<int>(int x) · closed');
        assert.deepEqual(await refs('Identity /*'),['Identity<T>','Identity(n)','Identity /*','Identity<int>'].map(k=>link(k)));
        // Only written type names participate in references.
        assert.deepEqual(await refs('Price{'),['Price{','Price p','Price(n)','Price[]'].map(k=>link(k,'Price')));
        assert.deepEqual(await query('definition',file,'p);'),link('p=','p'));
    }
    await verify();
    let latest;
    const save = event => { if (event.uri === file.doc.uri) latest=event; };
    updates.on('update',save);
    try {
        for (const invalid of [
            source.replace('Identity(n)','Identity(n,n)'),
            source.replace('var a=', 'var Identity=n; var a='),
            source.replace('return x;', 'return x+1;')
        ]) {
            await change(file,invalid);
            assert.equal(await query('definition',file,'Identity(n'),null);
            assert.deepEqual(await refs('Identity(n'),[]);
            assert.doesNotMatch((await query('hover',file,'Identity(n'))?.contents.value ?? '',/inferred|Identity<int>/);
            assert.equal(latest.version,file.doc.version);
            assert(latest.diagnostics.length);
        }
        // Keep the same callee span but change the inferred argument. The
        // compiler reports canonical text, even when the alias is string.
        await change(file,source.replace('Price p=Price(n);','string p="hello";'));
        await check('Identity /*','p);','text Identity<text>(text x)');
        await change(file,'// shifted 🎸\r\n'+source);
        await change(file,'',true);
        await verify();
        assert.deepEqual(latest.diagnostics,[]);
        const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
        assert((await bind(file)).valid);
        await verify();
        const other = await open('Sibling.gv','namespace Outside; public int Other(int n){return n;}');
        assert((await bind(file,other)).valid);
        await verify();
        const before=other.text;
        await change(other,before.replace('return n;', 'return missing;'));
        assert.equal(await query('definition',file,'Identity(n)'),null);
        assert.deepEqual(await refs('Identity(n)'),[]);
        await change(other,before);
        await verify();
        await change(file,source.replace('Identity(n)','Identity(n,n)'));
        assert.equal(await query('definition',file,'Identity(n'),null);
        await change(file,source);
        await verify();
        await bind();
        // The same spelling can name an ordinary function in a new revision.
        await change(file,'namespace Ledger; private int Identity(int x){return x;} public int main(int n){return Identity(n);}');
        assert.deepEqual(await query('definition',file,'Identity(n)'),link('Identity(int'));
        assert.doesNotMatch((await query('hover',file,'Identity(n)')).contents.value,/inferred|Identity</);
        const library = fs.readFileSync(path.resolve(__dirname,
            '../../CollectionContracts/LabelBatch.gv'),'utf8');
        const owner = await open('InferredLabels.gv',library);
        const client = `namespace Buyer;
import Labels;
private record Price{int cents;}
public int main(int n){
    var rows=FromColumns(Append(int[](),1),Append(Price[](),Price(n)));
    var answer=Latest(rows,1,Price(0));
    return answer.value.cents;
}`;
        await change(file,client);
        // The imported public templates belong to a library package.
        assert((await send('givePackage',{textDocuments:[owner.doc,file.doc],
            library:{modules:[],recordEntries:[]}})).valid);
        async function imported() {
            const key = 'Latest(rows';
            const signature = 'Lookup<Price> Latest<Price>(Batch<Price> batch, int key, Price fallback)';
            assert.equal((await query('hover',file,key))?.contents.value,'Give · '+signature+' · inferred');
            const help = await query('signatureHelp',file,'Price(0)');
            assert.equal(help.activeParameter,2);
            assert.equal(help.signatures[0].label,signature);
            const target = await query('definition',file,key);
            assert.equal(target.uri,owner.doc.uri);
            assert.deepEqual(target.range.start,at(owner,'Latest<T>'));
            assert.deepEqual(await refs(key),[target,link(key,'Latest')]);
            assert.equal((await query('hover',file,'rows=')).contents.value,'Batch<Price> rows');
            assert.equal((await query('hover',file,'value.cents')).contents.value,'Give · Price Lookup<Price>.value');
            assert.deepEqual(await query('definition',file,'cents;\n}'),link('cents;}','cents'));
        }
        await imported();
        // A direct projection has no local declaration to supply its type.
        await change(file,client.replace('var answer=', 'return ').replace(';\n    return answer.', '.'));
        await imported();
        await change(owner,library.replace('return batch.valid','return batch.missing'));
        assert.equal(await query('definition',file,'Latest(rows'),null);
        assert.equal(await query('hover',file,'Latest(rows'),null);
        assert.equal(await query('definition',file,'cents;\n}'),null);
        assert.equal(await query('signatureHelp',file,'Price(0)'),null);
        assert.deepEqual(await refs('Latest(rows'),[]);
        await change(owner,'// shifted 🎸\r\n'+library);
        await imported();
        console.log('PASS inferred calls, local and imported owners, signatures, source ranges and repair');
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
};
