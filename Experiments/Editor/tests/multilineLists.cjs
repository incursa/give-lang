// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {execFileSync} = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const crlf = s=>s.replaceAll('\n','\r\n');
const lists=crlf(`namespace Lists;
public T Last<T>(
    T[] xs, T seed,
) {
    T result=seed;
    foreach(T item in xs){result=item;}
    return result;
}
public T First<T>(T[] xs,T seed){
    foreach(var item in xs){return item;}
    return seed;
}`);
const left=crlf(`namespace Left;
import Lists;
public int Latest(int n,
){
    var other=Last<string>(string[](),"empty");
    return Last<int>(
        Append(int[](), /* nested (,) 🎸 */ n,
        ), // a comma, and a )
        -1,
    );
}`);
const right=crlf(`namespace Right;
import Lists;
public int Earliest(int n){
    return First<int>(
        Append(int[](),n), -2,
    );
}`);
const buyer=crlf(`namespace Buyer;
import Left; import Right;
private record T { int amount; }
private int Total(int x, int y, int z,
){return x+y+z;}
public int main(int n){
    return Total(
        if(n>0){Latest(n)}else{0}, /* after choice, ) */
        Earliest(n,
        ), // third
        123,
    );
}`);

// Review real compiler bytes. Two independent v24 callers share one v23
// template. Deliberately supply the dependency last when binding the editor.
function artifacts() {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-lists-'));
    const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    const run=(...args)=>execFileSync('dotnet',[cli,...args],{cwd});
    const pins=items=>items.flatMap(m=>['--module',m.file,m.pin.sha256]);
    function pack(name,text,version,...dependencies) {
        const source=name+'.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const raw=run('pack',...pins(dependencies),name,source);
        assert.equal(JSON.parse(raw).schema,'give.module.v'+version);
        const sha256=createHash('sha256').update(raw).digest('hex');
        const file=sha256+'.json';
        fs.writeFileSync(path.join(cwd,file),raw);
        return {pin:{sha256,bytes:raw.toString('base64')},file,text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'}};
    }
    try {
        const legacy=pack('Before','namespace Before; public int Plain(int n){return n;}',4);
        const lib=pack('Lists',lists,23);
        const a=pack('Left',left,24,lib);
        const b=pack('Right',right,24,lib);
        const moved=pack('Lists','// moved\r\n'+lists,23);
        fs.writeFileSync(path.join(cwd,'Buyer.gv'),buyer);
        const bytes=run('package',...pins([a,b,lib]),'Buyer.gv');
        return {lib,a,b,moved,bytes,legacy};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function multilineLists({session,updates,open,change,query,send,at}) {
    const latest=new Map();
    const record=event=>latest.set(event.uri,event.diagnostics);
    const hover=async (f,s)=>(await query('hover',f,s))?.contents.value;
    const refs=(f,s)=>session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,s),context:{includeDeclaration:true}});
    async function target(file,key,owner,decl) {
        const loc=await query('definition',file,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
    }
    async function signature(file,key,label,index) {
        const help=await query('signatureHelp',file,key);
        assert.equal(help?.signatures[help.activeSignature].label,label,key);
        assert.equal(help.activeParameter,index,key);
    }
    async function openTypes(doc) {
        assert.equal(await hover(doc,'T item'),'Give · declared T item · read-only element of T[]');
        assert.equal(await hover(doc,'var item'),'Give · inferred T item · read-only element of T[]');
        assert.equal(await hover(doc,'result=item'),'T result');
        assert.equal(await hover(doc,'item;}'),'T item');
        assert.match(await hover(doc,'foreach(T'),/original T\[\]/);
        assert.deepEqual((await query('completion',doc,'T item')).map(i=>i.label),['var','T']);
        assert.equal((await query('completion',doc,'item;}')).find(i=>i.label==='item').detail,'T');
        await target(doc,'T item',doc,'T>(\r\n');
        await target(doc,'item;}',doc,'item in xs){result');
        await target(doc,'item;}\r\n    return seed',doc,'item in xs){return');
        assert.equal((await refs(doc,'T item')).length,6);
        assert.equal((await refs(doc,'item;}')).length,2);
    }
    const bind=(docs,...modules)=>send('givePackage',{textDocuments:docs.map(f=>f.doc),
        library:{modules:modules.map(m=>m.pin),recordEntries:[]}});
    updates.on('update',record);
    try {
        const source=left.replace('Latest(','main(').replace('import Lists;',lists.split('namespace Lists;')[1].replaceAll('public','private'));
        const local=await open('LocalLists.gv',source,true);
        await openTypes(local);
        await change(local,source.replace('T item','int item'));
        assert.match(await hover(local,'int item'),/unverified/);
        assert(latest.get(local.doc.uri).some(d=>d.code==='GV2082'));
        await change(local,source.replace('T item','var item').replace('T result','var result'));
        assert.equal(await hover(local,'result=item'),'T result');
        assert.equal(await hover(local,'var item'),'Give · inferred T item · read-only element of T[]');

        const renamed=source.replaceAll(/\bT\b/g,'Element').replace('var item','Element item');
        await change(local,renamed);
        await target(local,'Element item in xs){return',local,'Element>(Element[]');
        assert.equal(await hover(local,'Element item in xs){return'),
            'Give · declared Element item · read-only element of Element[]');

        const lib=await open('Lists.gv',lists);
        const a=await open('Left.gv',left), b=await open('Right.gv',right);
        const client=await open('Buyer.gv',buyer);
        assert((await bind([lib,a,b,client])).valid,JSON.stringify([...latest]));
        await openTypes(lib);
        await target(a,'Last<int>',lib,'Last<T>');
        await target(client,'Latest(n)',a,'Latest(int');
        assert.equal((await refs(a,'Last<int>')).length,3);
        assert.equal((await refs(a,'Latest(int')).length,2);
        assert.equal(await hover(a,'Last<string>'),'Give · string Last<string>(string[] xs, string seed) · closed');
        await signature(a,'Append(','int Last<int>(int[] xs, int seed)',0);
        await signature(a,'-1,','int Last<int>(int[] xs, int seed)',1);
        for(const key of ['nested (','comma,']) assert.equal(await query('signatureHelp',a,key),null);
        const total='int Total(int x, int y, int z)';
        await signature(client,'if(n>',total,0);
        await signature(client,'Earliest(n',total,1);
        await signature(client,'123,',total,2);
        await signature(client,');\r\n}',total,2);
        await change(client,buyer.replace('123,','123,,'));
        assert.equal(await query('definition',client,'Latest(n)'),null);
        assert.deepEqual(await refs(client,'Latest(n)'),[]);
        assert(latest.get(client.doc.uri).some(d=>d.code==='MS2005'));
        assert.equal(await query('definition',lib,'T item'),null);
        assert.match(await hover(lib,'T item'),/unverified/);
        await change(client,buyer);
        await openTypes(lib);
        await change(lib,'// 🎸\r\n'+lists);
        await target(a,'Last<int>',lib,'Last<T>');
        await openTypes(lib);

        const sealed=artifacts();
        const old=await open('OldCaller.gv','namespace Earlier; import Before; public int main(){return Plain(5);}');
        assert((await bind([old],sealed.legacy)).valid);
        await target(old,'Plain(5)',sealed.legacy,'Plain(int');
        assert((await bind([a],sealed.lib)).valid);
        await target(a,'Last<int>',sealed.lib,'Last<T>');
        await signature(a,'-1,','int Last<int>(int[] xs, int seed)',1);
        const link=await bind([client],sealed.a,sealed.b,sealed.lib);
        assert(link.valid);
        const plan=()=>send('givePackagePlan',{id:link.id,textDocuments:[client.doc]});
        assert.deepEqual(Buffer.from((await plan()).bytes,'base64'),sealed.bytes);
        await target(client,'Latest(n)',sealed.a,'Latest(int');
        await target(client,'Earliest(n',sealed.b,'Earliest(int');
        assert.equal((await refs(client,'Latest(n)')).length,2);
        const imports=await query('completion',client,'Latest(n)');
        assert(imports.some(i=>i.label==='Latest'));
        assert(!imports.some(i=>i.label==='Last'));
        await assert.rejects(bind([client],sealed.a,sealed.b),e=>e.code===-32602);
        await assert.rejects(bind([client],sealed.a,sealed.b,sealed.moved),e=>e.code===-32602);
        await target(client,'Latest(n)',sealed.a,'Latest(int');
        assert.deepEqual(Buffer.from((await plan()).bytes,'base64'),sealed.bytes);
        await change(client,buyer.replace('Latest(n)','Latest(n,)'));
        assert.equal(await query('definition',client,'Latest(n,'),null);
        await assert.rejects(plan(),e=>e.code===-32602);
        await change(client,'// shifted\r\n'+buyer);
        await target(client,'Latest(n)',sealed.a,'Latest(int');
        await signature(client,'123,',total,2);
        console.log('PASS Give multiline signatures, open foreach slots, edited source and v4/v23/v24 pins');
    } finally {
        updates.off('update',record);
        await send('givePackage',{textDocuments:[]});
    }
};
