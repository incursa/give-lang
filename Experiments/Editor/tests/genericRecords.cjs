// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function genericRecords({session, updates, open, change, query, send, check, at}) {
    const source = `namespace Shop;
private const Box< /* 🎸 */ Pair<int>> Saved = Box<Pair<int>>(Pair<int>(3, 7));
private Pair<int> Get(Box<Pair<int>> b) { return (b.value); }
public int main(int n) {
    var item = Id<Box<Pair<int>>>(Box<Pair<int>>(Pair<int>(n, 1/0)));
    return item.value.first + Saved.value.second + Get(Saved).first;
}
private T Id<T>(T x) { return x; }
private record Pair<T> { T first; T second; }
private record Box<T> { T value; }`;
    const file = await open('Products.gv',source,true);
    const describe = () => send('profile',{textDocument:file.doc, describeEntry:true,
        expectedManifest:JSON.stringify({schema:'give.project.v3',source:'Products.gv'})});
    const hover = async token => (await query('hover',file,token))?.contents.value;
    async function target(from,to) {
        const def = await query('definition',file,from);
        assert.equal(def?.uri,file.doc.uri,from);
        assert.deepEqual(def.range.start,at(file,to),from);
    }
    const uses = async token => (await session.sendRequest('textDocument/references',{textDocument:file.doc,
        position:at(file,token),context:{includeDeclaration:true}})).map(r=>r.range.start);
    async function suggestions(token) {
        const result = await query('completion',file,token);
        assert.doesNotMatch(JSON.stringify(result),/\.of_|G[34]_(?:Box|Pair)_/);
        return Object.fromEntries(result.map(s=>[s.label,s.detail]));
    }
    assert.equal((await describe()).output,'int');
    await check(file,'Saved','Box<Pair<int>>','1 checked field',file,'Saved.value');
    assert.equal(await hover('Box<T>'),'Give · private record Box<T>');
    assert.equal(await hover('T second'),'Give · open type parameter T of Pair<T>');
    assert.equal(await hover('first; T'),'Give · T Pair<T>.first');
    assert.equal(await hover('Box< /*'),'Give · record Box<Pair<int>> · closed');
    assert.equal(await hover('Pair<int>> Saved'),'Give · record Pair<int> · closed');
    assert.equal(await hover('Pair<int>>>(Box'),'Give · record Pair<int> · closed');
    assert.equal(await hover('Box<Pair<int>>(Pair'),'Give · Box<Pair<int>>(Pair<int> value) · closed');
    assert.equal(await hover('value.second'),'Give · Pair<int> Box<Pair<int>>.value');
    assert.equal(await hover('second +'),'Give · int Pair<int>.second');
    assert.equal(await hover('item.value'),'Box<Pair<int>> item');
    assert.equal(await hover('first +'),'Give · int Pair<int>.first');
    for (const [from,to] of [['T second','T> { T first'],['T value','T> { T value'],['Box< /*','Box<T>'],
        ['Pair<int>> Saved','Pair<T>'],['Box<Pair<int>> b','Box<T>'],['Pair<int> Get','Pair<T>'],
        ['Box<Pair<int>>>','Box<T>'],['Pair<int>>>(Box','Pair<T>'],['Pair<int>(3','Pair<T>'],
        ['value.second','value; }'],['second +','second;'],['first +','first; T'],['first;\n}','first; T']])
        await target(from,to);
    assert.deepEqual(await uses('Saved ='),['Saved =','Saved.value','Saved).'].map(t=>at(file,t)));
    assert.deepEqual(Object.keys(await suggestions('T second')),['T','int','bool']);
    assert.deepEqual(await uses('T second'),['T> { T first','T first','T second'].map(t=>at(file,t)));
    assert.deepEqual(await uses('first; T'),['first +','first;\n}','first; T'].map(t=>at(file,t)));
    const pairUses = await uses('Pair<T>');
    for (const name of ['Pair<int>> Saved','Pair<int> Get','Pair<int>>>(Box','Pair<int>(3','Pair<T>'])
        assert(pairUses.some(p=>p.line===at(file,name).line && p.character===at(file,name).character),name);
    assert.equal((await query('signatureHelp',file,'7));')).signatures[0].label,'Pair<int>(int first, int second)');
    const types = await suggestions('Pair<int>> Saved');
    assert(types.int && types.string && !types.view && !types.T);
    assert.equal(types.Pair,'Local record Pair<T>');
    assert.equal((await suggestions('second +')).second,'int · Pair<int> field');
    assert.equal((await suggestions('item.value')).Box,'Box<T>(T value)');

    let latest;
    const save = update => { if (update.uri === file.doc.uri) latest = update; };
    updates.on('update',save);
    try {
        for (const [from,to,code] of [['T second','bool[] second','GV2085'],['3, 7','3','MS5107'],
            ['3, 7','true, 7','MS5108'],['3, 7','3, 1/0','GV2015'],['Pair<int>> Saved','Pair<view>> Saved','GV2084'],
            ['Pair<int>> Saved','Pair<bool>> Saved','MS3058']]) {
            await change(file,source.replace(from,to));
            await assert.rejects(describe(),e=>e.code===-32803);
            assert.equal(latest.version,file.doc.version);
            const [issue] = latest.diagnostics;
            assert.equal(issue.code,code,issue.message);
            assert.doesNotMatch(issue.message,/G[34]_(?:Box|Pair)_/);
            assert.match(await hover('Box< /*'),/unverified/);
            assert.equal(await query('definition',file,'second +'),null);
            assert.equal(await hover('second +'),undefined);
            assert.equal((await suggestions('second +')).second,undefined);
        }
        await change(file,'// moved\r\n' + source.replaceAll('second','price'));
        await change(file,source,true);
        await target('price +','price;');
        assert.equal(await hover('price +'),'Give · int Pair<int>.price');
        assert.deepEqual(latest.diagnostics,[]);
        assert.equal((await suggestions('price +')).second,undefined);
    } finally { updates.off('update',save); }

    // Two source spellings may share one closed layout. Direct syntax keeps
    // its spelling. An inferred local can report either source alias.
    const aliases = `namespace Shop;
private record Box<T>{T value;}
private record Pair<T>{T first;T second; }
private const Box<Pair<string>> Saved = Box<Pair<text>>(Pair<string>("a","b"));
public string main(){var item=Box<Pair<text>>(Pair<text>("c","d")); return item.value.first + Saved.value.second;}`;
    await change(file,aliases);
    assert.equal((await describe()).output,'text');
    assert.equal(await hover('Pair<string>> Saved'),'Give · record Pair<string> · closed');
    assert.equal(await hover('Pair<text>>(Pair'),'Give · record Pair<text> · closed');
    assert.match(await hover('item.value'),/^Box<Pair<(?:text|string)>> item$/);
    assert.match(await hover('first +'),/^Give · (text|string) Pair<\1>\.first$/);
    assert.equal(await hover('second;}'),'Give · string Pair<string>.second');

    // User-defined names resembling layout labels remain ordinary records.
    await change(file,`namespace Shop;
private record Box<T>{T value;}
private record G3_Box_int {int n;}
public int main(){var a=G3_Box_int(1); var b=Box<int>(2); return a.n+b.value;}`);
    assert.equal((await describe()).output,'int');
    assert.equal(await hover('a.n+'),'G3_Box_int a');
    assert.equal(await hover('b.value'),'Box<int> b');
    await target('n+b','n;}');
    console.log('PASS Give generic records, nested slots and projections, scoped references, invalidation and repair');
};
