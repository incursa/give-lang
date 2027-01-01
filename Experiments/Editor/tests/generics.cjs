// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function generics({session, updates, open, change, query, send, check, at}) {
    const source = `namespace Shop;
private record Price { int cents; int other; }
private const int Base = Choose<int>(true, Identity<int>(5), 1/0);
public int main(int n) {
    var total = Identity<Price>(Price(n, 1/0)).cents;
    return Choose<int>(n < (total >> 1) || n == 0, Relay<int>(total), Base);
}
private A Relay<A>(A x) { return Identity<A>(x); }
private T Choose<T>(bool test, T yes, T no) { return if (test) { yes } else { no }; }
private T Identity<T>(T value) { return (value); }`;
    const file = await open('Generics.gv', source, true);
    const hover = async token => (await query('hover', file, token))?.contents.value;
    const describe = () => send('profile',{textDocument:file.doc, describeEntry:true,
        expectedManifest:JSON.stringify({schema:'give.project.v3',source:'Generics.gv'})});
    async function target(from, to) {
        const def = await query('definition',file,from);
        assert.equal(def?.uri,file.doc.uri,from);
        assert.deepEqual(def.range.start,at(file,to),from);
    }
    async function labels(doc, token) {
        const result = await query('completion',doc,token);
        assert(!JSON.stringify(result).includes('.of_'));
        return result.map(r => r.label);
    }

    assert.equal((await describe()).output,'int');
    await check(file,'Base','int','5',file,'Base);');
    assert.equal(await hover('Identity<T>'),'Give · T Identity<T>(T value) · private generic helper');
    assert.equal(await hover('Identity<A>'),'Give · A Identity<A>(A value) · open forwarding');
    assert.equal(await hover('Identity<int>'),'Give · int Identity<int>(int value) · closed');
    assert.equal(await hover('Price>(Price'),'Give · Price Identity<Price>(Price value) · closed');
    assert.equal(await hover('A>(x)'),'Give · open type parameter A of Relay<A>');
    assert.equal(await hover('cents;\n    return'),'Give · int Price.cents');
    for (const [from,to] of [['Identity<int>','Identity<T>'],['Identity<A>','Identity<T>'],
        ['T Identity','T>(T value'],['T yes','T>(bool'],['A>(x)','A>(A x)'],
        ['Price>(Price','Price {'],['cents;\n    return','cents; int'],['value);','value) {']])
        await target(from,to);
    const refs = await session.sendRequest('textDocument/references',{textDocument:file.doc,
        position:at(file,'T Identity'),context:{includeDeclaration:true}});
    assert.deepEqual(refs.map(r=>r.range.start),['T Identity','T>(T value','T value'].map(t=>at(file,t)));
    const help = await query('signatureHelp',file,'Relay<int>');
    assert.equal(help.activeParameter,1);
    assert.equal(help.signatures[0].label,'int Choose<int>(bool test, int yes, int no)');
    assert.deepEqual(await labels(file,'A>(x)'),['A']);
    assert.deepEqual(await labels(file,'T yes'),['T','bool','int']);
    const types = await labels(file,'Price>(Price');
    for (const name of ['int','string','bool','bytes','Price']) assert(types.includes(name),name);
    for (const name of ['T','view','ints','Identity','n']) assert(!types.includes(name),name);
    const proposal = (await query('completion',file,'Relay<int>')).find(x=>x.label==='Identity');
    assert.equal(proposal.detail,'T Identity<T>(T value)');
    assert.equal(proposal.textEdit.newText,'Identity');

    let latest;
    const save = update => { if (update.uri === file.doc.uri) latest = update; };
    updates.on('update',save);
    try {
        for (const [call,code,where] of [['Identity<view>(5)','GV2084','view>'],
            ['Identity<int>(5,1)','MS5107','Identity<int>'],['Identity<int>(false)','MS5108','false)'],
            ['Identity()','GV2084','Identity()']]) {
            await change(file,source.replace('Identity<int>(5)',call));
            await assert.rejects(describe(),e=>e.code===-32803);
            assert.equal(latest.version,file.doc.version);
            const [issue] = latest.diagnostics;
            assert.equal(issue.code,code,issue.message);
            assert.deepEqual(issue.range.start,at(file,where));
            assert.doesNotMatch(issue.message,/\.of_/);
            assert.match(await hover(call),/unverified|explicit type argument required/);
            assert.equal(await hover('Base);'),'Give · const int Base');
        }
        await change(file,source.replace('Identity<int>(5)','Identity(5)'));
        assert.equal((await describe()).output,'int');
        assert.deepEqual(latest.diagnostics,[]);
        await target('Identity(5)','Identity<T>');
        assert.equal(await hover('Identity(5)'),'Give · int Identity<int>(int value) · inferred');
        await check(file,'Base','int','5',file,'Base);');
        await change(file,source.replace('Identity<int>(5)','Identity<int>(false)'));
        assert.equal((await query('signatureHelp',file,'false)')).signatures[0].label,'T Identity<T>(T value)');
        await change(file,source.replace('Identity<int>(5)','Identity<in'));
        assert((await labels(file,'in, 1/0)')).includes('int'));
        await change(file,source.replace('return (value);','return value + 1;'));
        await assert.rejects(describe(),e=>e.code===-32803);
        assert.equal(latest.diagnostics[0].code,'GV2082');
        assert.match(await hover('Identity<int>'),/unverified/);
        await change(file,'// moved 🎸\r\n' + source.replace('Identity<int>(5)','Identity<int>(9)'));
        await change(file,'',true);
        await check(file,'Base','int','9',file,'Base);');
        assert.deepEqual(latest.diagnostics,[]);
        await target('Identity<int>','Identity<T>');
        assert.match(await hover('Identity<int>'),/ · closed$/);
    } finally { updates.off('update',save); }

    const helper = await open('Helper.gv',
        'namespace Tax; private T Identity<T>(T x){return x;} public int Cost(){return Identity<int>(4);}');
    const other = await open('Other.gv','namespace Use; import Tax; public int Total(){return Cost();}');
    const sibling = await open('Peer.gv','namespace Tax; public int Estimate(){return Cost();}');
    const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
    assert((await bind(helper,other,sibling)).valid);
    const peers = await labels(sibling,'Cost()');
    assert(peers.includes('Cost'));
    // A private helper with a portable signature is visible to namespace peers.
    assert(peers.includes('Identity'),'missing helper in the same namespace');
    const names = await labels(other,'Cost()');
    assert(names.includes('Cost') && !names.includes('Identity'));
    await change(sibling,sibling.text.replace('Cost()','Identity<int>(4)'));
    const peerTarget = await query('definition',sibling,'Identity<int>');
    assert.equal(peerTarget?.uri,helper.doc.uri);
    assert.deepEqual(peerTarget.range.start,at(helper,'Identity<T>'));
    assert.equal((await query('hover',sibling,'Identity<int>')).contents.value,
        'Give · int Identity<int>(int x) · closed');
    await change(sibling,sibling.text.replace('Identity<int>(4)','Cost()'));
    assert.equal((await query('definition',sibling,'Cost()')).uri,helper.doc.uri);
    await change(other,other.text.replace('Cost()','Identity<int>(4)'));
    assert.equal(await query('definition',other,'Identity'),null);
    assert.equal(await query('hover',other,'Identity'),null);
    assert.doesNotMatch((await query('hover',helper,'Identity<int>')).contents.value,/ · closed$/);
    await change(other,other.text.replace('Identity<int>(4)','Cost()'));
    assert.equal((await query('definition',other,'Cost()')).uri,helper.doc.uri);
    assert.match((await query('hover',helper,'Identity<int>')).contents.value,/ · closed$/);
    await bind();
    console.log('PASS Give open and closed helpers, source navigation, private scope and repair');
};
