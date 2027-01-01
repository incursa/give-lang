// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {execFileSync} = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const library = `namespace AliasLists;
public T Pick<T>(T[] xs,T[] ys,T seed){
    T result=seed; T[] alias=xs;
    foreach(T item in alias){result=item;}
    return result;
}
public U First<U>(U[] rows,U seed){
    var selected=rows;
    foreach(U next in selected){return next;}
    return seed;
}
public A[] Twice<A>(A[] values){
    var snapshot=values;
    A[] state=snapshot;
    foreach(var row in snapshot){state=Append(state,row);}
    return state;
}`.replaceAll('\n','\r\n');
const main = `public int main(int n){
    var unused=Pick<string>(string[](),string[](),"");
    return Pick<int>(Append(int[](),n),Append(int[](),n+1),-1);
}`;
const client = 'namespace Buyer; import AliasLists; private int alias(int n){return n;} '+main;

// Same-length source edits must change both the selected parameter and
// the authenticated library identity, even with an unchanged caller.
function pack(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-alias-'));
    try {
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const source='Aliases.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const bytes=execFileSync('dotnet',[cli,'pack','AliasLists',source],{cwd});
        assert.equal(JSON.parse(bytes).schema,'give.module.v23');
        const sha256=createHash('sha256').update(bytes).digest('hex');
        return {text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},pin:{sha256,bytes:bytes.toString('base64')}};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function genericAliases({session,updates,open,change,query,send,at}) {
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const refs=async(f,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}})).map(r=>r.range.start);
    async function target(f,key,owner,decl) {
        const loc=await query('definition',f,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
    }
    async function checked(f,param) {
        await target(f,'alias){result',f,'alias='+param);
        await target(f,param+';',f,param+',');
        await target(f,'T item',f,'T>(T[]');
        assert.deepEqual(await refs(f,'alias){result'),[at(f,'alias='+param),at(f,'alias){result')]);
        assert.deepEqual(await refs(f,param+';'),[at(f,param+','),at(f,param+';')]);
        assert.equal(await hover(f,'alias){result'),'Give · T[] alias · read-only iteration source from '+param);
        assert.equal(await hover(f,'T item'),'Give · declared T item · read-only element of T[]');
        assert.equal(await hover(f,'result=item'),'T result');
        assert.equal((await query('completion',f,'item;}')).find(s=>s.label==='item').detail,'T');
        await target(f,'selected){return',f,'selected=rows');
        await target(f,'U next',f,'U>(U[]');
        assert.equal(await hover(f,'next;}'),'U next');
        // The active source and accumulator are both A[]. Only one is read-only.
        assert.equal(await hover(f,'var snapshot'),'Give · inferred A[] snapshot');
        assert.equal(await hover(f,'snapshot){state'),'Give · A[] snapshot · read-only iteration source from values');
        assert.equal(await hover(f,'state=Append'),'A[] state');
        assert.equal(await hover(f,'var row'),'Give · inferred A row · read-only element of A[]');
        assert.equal((await refs(f,'snapshot=values')).length,3);
    }

    const local=await open('LocalAliases.gv',library.replaceAll('public','private')+main,true);
    await checked(local,'xs');
    await target(local,'T[] alias',local,'T>(T[]');
    const reordered=local.text.replace('T result=seed; T[] alias=xs;', 'var alias=ys; var result=seed;')
        .replace('var selected','U[] selected');
    await change(local,reordered);
    await checked(local,'ys');
    await target(local,'U[] selected',local,'U>(U[]');
    assert.equal(await hover(local,'var alias'),'Give · inferred T[] alias');

    const lib=await open('AliasLists.gv',library);
    const user=await open('AliasBuyer.gv',client);
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),library:{modules,recordEntries:[]}});
    const docs=[lib,user];
    const plan=(id,files)=>send('givePackagePlan',{id,textDocuments:files.map(f=>f.doc)});
    const changed=library.replace('alias=xs','alias=ys');
    let issues=[];
    const save=e=>{if(e.uri===lib.doc.uri) issues=e.diagnostics;};
    updates.on('update',save);
    try {
        const source=await bind(docs);
        assert(source.valid);
        await checked(lib,'xs');
        const before=await plan(source.id,docs);
        await change(lib,changed);
        await checked(lib,'ys');
        const after=await plan(source.id,docs);
        assert.notEqual(before.bytes,after.bytes);
        await change(lib,changed.replace('state=Append','snapshot=Append'));
        assert.match(await hover(lib,'var row'),/unverified/);
        const dependency = issues.find(d=>d.code==='GV2082');
        assert.equal(dependency?.message,'The iteration source cannot depend on the changing accumulator.');
        assert.deepEqual(dependency.range,{start:at(lib,'snapshot){'),end:at(lib,'snapshot){',8)});
        assert.doesNotMatch(await hover(lib,'snapshot=Append')||'',/iteration source/);
        assert.equal(await query('definition',lib,'T item'),null);
        assert.equal(await query('definition',user,'Pick<int>'),null);
        await assert.rejects(plan(source.id,docs),e=>e.code===-32602);
        await change(lib,'// moved 🎸\r\n'+changed);
        await checked(lib,'ys');
        await target(user,'Pick<int>',lib,'Pick<T>');

        const original=pack(library), revised=pack(changed);
        const one=await bind([user],original.pin);
        assert(one.valid);
        await target(user,'Pick<int>',original,'Pick<T>');
        assert.equal((await plan(one.id,[user])).bytes,before.bytes);
        const two=await bind([user],revised.pin);
        assert(two.valid);
        await assert.rejects(plan(one.id,[user]),e=>e.code===-32801);
        await assert.rejects(bind([user],{...original.pin,sha256:revised.pin.sha256}),e=>e.code===-32602);
        await target(user,'Pick<int>',revised,'Pick<T>');
        assert.equal((await plan(two.id,[user])).bytes,after.bytes);
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS generic foreach aliases, shifted source, mutation rejection and reviewed pins');
};
