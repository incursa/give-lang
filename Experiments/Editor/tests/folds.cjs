// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function folds({session,updates,open,change,query,send,at}) {
    const source = `namespace Stats;
private record Row { int total; int last; }
private Row Add(Row old,int i){return Row(old.total+i,i);}
public int main(int n){
    var x=Fold(3,Row(n,0),Add).total;
    return FoldBytes(Byte(7),Row(x,0),Add).last;
}`;
    const file = await open('Stats.gv',source,true);
    const labels = async (doc,key)=>(await query('completion',doc,key)).map(s=>s.label).sort();
    const hover = async (doc,key)=>(await query('hover',doc,key))?.contents.value;
    async function target(doc,key,owner,decl) {
        const result=await query('definition',doc,key);
        assert.equal(result?.uri,owner.doc.uri,key);
        assert.deepEqual(result.range.start,at(owner,decl),key);
    }
    for (const [key,decl] of [['total;\n','total; int'],['last;\n','last; }']]) {
        await target(file,'Add).'+key,file,'Add(Row');
        await target(file,key,file,decl);
        assert.deepEqual(await labels(file,key),['last','total']);
        assert.deepEqual(await labels(file,'Add).'+key),['Add']);
    }
    assert.equal(await hover(file,'Fold('),'Give · Row Fold(int count, Row seed, (Row, int) → Row step)');
    assert.equal((await query('signatureHelp',file,'Add).last')).signatures[0].label,
        'Row FoldBytes(bytes input, Row seed, (Row, int) → Row step)');
    const refs=await session.sendRequest('textDocument/references',{textDocument:file.doc,
        position:at(file,'Add(Row'),context:{includeDeclaration:true}});
    assert.deepEqual(refs.map(r=>r.range.start),['Add(Row','Add).total','Add).last'].map(k=>at(file,k)));
    await change(file,source.replace('Row(n,0)','n'));
    assert.equal(await query('definition',file,'Add).total'),null);
    assert.deepEqual(await labels(file,'total;\n'),[]);
    await change(file,'// shifted 🎸\n'+source);
    await target(file,'Add).total',file,'Add(Row');
    await change(file,`namespace Stats;
private char Keep(char x,int i){return x;}
private int Other(int x,int i){return x;}
public char main(int n){return Fold(n,'a',Keep);}`);
    assert.deepEqual(await labels(file,'Keep);'),['Keep']);

    await change(file,`namespace Stats;
private record Mark { char letter; int position; }
private Mark Visit(Mark item,int i){return item;}
public int main(int n){return FoldBytes(Byte(n),Mark('a',0),Visit).position;}`);
    assert.deepEqual(await labels(file,'Visit).'),['Visit']);
    await target(file,'position;}',file,'position; }');

    // One step is private to the library. Its executable body must remain
    // linked without being offered as a callable public name to the client.
    const library = `namespace Steps;
private int Hidden(int x,int i){return x+i;}
public int Total(int x){return Fold(3,x,Hidden);}
public int Next(int x,int i){return x+i;}`;
    const lib=await open('Steps.gv',library);
    const app=await open('Client.gv',`namespace Client; import Steps;
public int Read(int n){return FoldBytes(Byte(9),Total(n),Next);}`);
    const versions=()=>[lib,app].map(f=>({...f.doc}));
    const {valid,id}=await send('givePackage',{textDocuments:versions(),library:{modules:[],recordEntries:[]}});
    assert(valid);
    const before=versions();
    const plan=await send('givePackagePlan',{id,textDocuments:before});
    assert.deepEqual(plan.entries,['Client.Read','Steps.Next','Steps.Total']);
    const model=JSON.parse(Buffer.from(plan.bytes,'base64'));
    const bodies=model.bodies.flatMap(b=>b.exports);
    assert(bodies.some(b=>b.name==='Steps.Hidden'));
    const operations=bodies.flatMap(b=>b.plan.steps.map(s=>s.activity.name));
    assert(operations.includes('Fold.Steps.Hidden') && operations.includes('FoldBytes.Steps.Next'));
    await target(lib,'Hidden);',lib,'Hidden(int');
    await target(app,'Next);',lib,'Next(int');
    assert.deepEqual(await labels(app,'Next);'),['Next']);
    let latest;
    const note=d=>{if (d.uri===app.doc.uri) latest=d.diagnostics;};
    updates.on('update',note);
    try {
        await change(lib,library.replace('Next(int x,int i){return x+i;','Next(int x,int i){return Total(x)+i;'));
        assert.equal(await query('definition',app,'Next);'),null);
        assert(latest.some(d=>d.code==='GV4003'));
        assert.deepEqual(await labels(app,'Next);'),[]);
        await assert.rejects(send('givePackagePlan',{id,textDocuments:before}));
        await change(lib,'// repaired\n'+library);
        await target(app,'Next);',lib,'Next(int');
        assert.deepEqual(latest,[]);
        assert.equal((await send('givePackagePlan',{id,textDocuments:versions()})).bytes,plan.bytes);
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS Fold and FoldBytes signatures, step references, field navigation, private linking and import repairs');
};
