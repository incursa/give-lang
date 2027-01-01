// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const library = `namespace Data;
public record Pair<Z /* 🎸 */,A>{Z key; A value;}
public Y Pick<X,Y>(Pair<X,Y> p){return p.value;}
public Pair<X,Y> Make<X,Y>(X k,Y v){return Pair<X,Y>(k,v);}`;
const restricted = '// moved\r\n'+library.replace('A value;', 'private A value;');
const head = 'namespace Client; import Data; private record Item{int n;} private int key(int x){return -99;} ';
const caller = head+'public int main(int n){Pair<int,Item> p=Pair<int,Item>(3,Item(n));return p.key+Pick<int,Item>(p).n+p.value.n;}';
const factory = caller.replace('Pair<int,Item>(3','Make<int,Item>(3').replace('+p.value.n','');

function seal(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-pair-'));
    try {
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const source='Pairs.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const bytes=execFileSync('dotnet',[cli,'pack','Data',source],{cwd});
        const sha256=createHash('sha256').update(bytes).digest('hex');
        return {text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},pin:{sha256,bytes:bytes.toString('base64')}};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function templatePairs({session,updates,open,change,query,send,at}) {
    const lib=await open('Pairs.gv',library);
    const user=await open('PairUser.gv',caller);
    const docs=[lib,user];
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),library:{modules,recordEntries:[]}});
    const plan=(id,files)=>send('givePackagePlan',{id,textDocuments:files.map(f=>f.doc)});
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const refs=async(f,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}})).map(r=>[r.uri,r.range.start]);
    async function target(f,key,owner,decl) {
        const loc=await query('definition',f,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
    }
    async function absent(key) {
        assert.equal(await query('definition',user,key),null,key);
        assert.equal(await query('hover',user,key),null,key);
        assert.deepEqual(await refs(user,key),[],key);
    }
    async function checked(owner) {
        await target(user,'Pair<int,Item> p',owner,'Pair<Z');
        await target(user,'Pair<int,Item>(3',owner,'Pair<Z');
        await target(user,'Item>(3',user,'Item{');
        await target(user,'key+',owner,'key;');
        await target(user,'value.n',owner,'value;');
        await target(user,'n+p',user,'n;');
        assert.equal(await hover(user,'Pair<int,Item>(3'),'Give · Pair<int,Item>(int key, Item value) · closed');
        assert.equal(await hover(user,'value.n'),'Give · Item Pair<int,Item>.value');
        assert.deepEqual(await refs(user,'key+'),[[owner.doc.uri,at(owner,'key;')],[user.doc.uri,at(user,'key+')]]);
    }
    async function privateView(owner) {
        await target(user,'Make<int',owner,'Make<X');
        await target(user,'key+',owner,'key;');
        assert.deepEqual((await query('completion',user,'key+')).map(s=>s.label),['key']);
        await change(user,head+'public int main(int n){return Make<int,Item>(3,Item(n)).; }');
        assert.deepEqual((await query('completion',user,'; }')).map(s=>s.label),['key']);
        await change(user,caller.replace('Pair<int,Item>(3','Make<int,Item>(3'));
        await absent('value.n');
        assert(issues.some(d=>d.code==='GV2090'));
        await change(user,factory);
    }

    let issues=[];
    const save=e=>{if(e.uri===user.doc.uri) issues=e.diagnostics;};
    updates.on('update',save);
    try {
        const source=await bind(docs);
        assert(source.valid);
        await checked(lib);
        assert.deepEqual(await refs(lib,'key;'),await refs(user,'key+'));
        const before=await plan(source.id,docs);
        // Import validation failed. A fallback parse as a less-than expression
        // must not turn the constructor into another reference to the conflict.
        for(const [decl,block] of [['Pair){','int Pair){'],['Pair=n','int n){var Pair=n;']]) {
            await change(user,head+'public int main('+block+'return Pair<int,int>(3,8).value;}');
            await absent('Pair<int');
            assert(issues.some(d=>d.code==='MS5104'));
            assert.deepEqual(await refs(user,decl),[[user.doc.uri,at(user,decl)]]);
        }
        for(const call of ['key(Pair<int,int>(3,8).key)', 'Pair<int,Pair<int,int>>(3,Pair<int,int>(1,2)).key',
            'Pair<Pair<int,int>,int>(Pair<int,int>(1,2),3).value']) {
            await change(user,head+'public int main(int Pair){return '+call+';}');
            await absent('Pair<');
            assert(issues.some(d=>d.code==='MS5104'));
        }
        const comparison='public int main(int Pair){return if(Pair < 9){1}else{0};}';
        await change(user,head+comparison);
        await target(user,'Pair <',user,'Pair){');
        await change(user,head.replace('import Data;','')+comparison);
        await target(user,'Pair <',user,'Pair){');
        assert.equal((await refs(user,'Pair <')).length,2);
        const shadow='private bool Either(bool a,bool b){return a || b;} '+
            'public int main(int Pair,int x,int y){return if(Either(Pair < x, y > (3))){1}else{0};}';
        await change(user,head.replace('import Data;','')+shadow);
        await target(user,'Pair <',user,'Pair,int');
        assert.equal(issues.length,0);

        await change(user,caller);
        await change(lib,restricted);
        await absent('Pair<int,Item>(3');
        assert(issues.some(d=>d.code==='GV2090'));
        await assert.rejects(plan(source.id,docs),e=>e.code===-32602);
        await change(user,factory);
        await target(lib,'value;}\npublic Pair',lib,'value;');
        await privateView(lib);
        const after=await plan(source.id,docs);
        await change(lib,'// shifted\n'+library);
        await change(user,caller);
        await checked(lib);

        const published=seal(library), hidden=seal(restricted);
        const one=await bind([user],published.pin);
        assert(one.valid);
        await checked(published);
        assert.equal((await plan(one.id,[user])).bytes,before.bytes);
        await change(user,factory);
        const two=await bind([user],hidden.pin);
        assert(two.valid);
        await change(user,caller);
        await absent('Pair<int,Item>(3');
        assert(issues.some(d=>d.code==='GV2090'));
        await change(user,factory);
        await assert.rejects(plan(one.id,[user]),e=>e.code===-32801);
        await privateView(hidden);
        assert.equal((await plan(two.id,[user])).bytes,after.bytes);
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS generic pair navigation, conflicts, private projections and sealed edits');
};
