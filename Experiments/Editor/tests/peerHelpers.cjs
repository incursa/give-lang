// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const {execFileSync}=require('node:child_process');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const helper='namespace Plain;\r\n// 🎸\r\nprivate T Id<T>(T x){return x;}';
const local='namespace Plain;\r\npublic int main(int n){return Id<int>(n);}';
const client='namespace Buyer; import Plain; public int Use(int n){return main(n);}';
// Only the consumer supplies main in a sealed deployment.
const exported=local.replace('main(', 'Apply(');
const consumer='namespace Buyer; import Plain; public int main(int n){return Apply(n);}';
const series='namespace Sequences; public record Series<E>{E[] values;}';
const history=`namespace History;
import Sequences;
private T LastOr<T>(Series<T> samples,T fallback){
    var result=fallback;
    foreach(T row in samples.values){result=row;}
    return result;
}`;
const station=`namespace History;
private record Reading{int value;}
public int Latest(int n){
    var samples=Series<Reading>(Append(Reading[](),Reading(n)));
    return LastOr<Reading>(samples,Reading(0)).value;
}`;
const display='namespace Display; import History; public int main(int n){return Latest(n);}';

// Authenticate the actual ordered sources, not argument order or open file names.
function artifacts() {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-peer-'));
    const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    const run=(...args)=>execFileSync('dotnet',[cli,...args],{cwd});
    function write(name,text) {
        const source=name+'.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        return source;
    }
    const pins=modules=>modules.flatMap(m=>['--module',m.file,m.pin.sha256]);
    function pack(name,texts,version,...deps) {
        const sources=texts.map((text,i)=>write(name+i,text));
        const raw=run('pack',...pins(deps),name,...sources);
        const model=JSON.parse(raw);
        if(version) assert.equal(model.schema,'give.module.v'+version);
        const sha256=createHash('sha256').update(raw).digest('hex');
        const file=sha256+'.json';
        fs.writeFileSync(path.join(cwd,file),raw);
        const locations=model.sources.map((text,i)=>({text,doc:{uri:'give-module:/'+sha256+'/'+i+'.gv.txt'}}));
        return {file,pin:{sha256,bytes:raw.toString('base64')},locations};
    }
    try {
        const plain=pack('Plain',[exported,helper],27);
        const shifted=pack('Plain',[helper,'// moved 🎸\r\n'+exported],27);
        // Moving the declaration also changes the ordinal of its source.
        assert.notEqual(plain.locations.findIndex(s=>s.text.includes('Apply(int')),
            shifted.locations.findIndex(s=>s.text.includes('Apply(int')));
        const dep=pack('Sequences',[series]);
        const peer=pack('History',[station,history],28,dep);
        const before=run('package',...pins([plain]),write('Client',consumer));
        const after=run('package',...pins([peer,dep]),write('Display',display));
        return {plain,shifted,dep,peer,before,after};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function peerHelpers({session,updates,open,change,query,send,at}) {
    const lib=await open('PeerHelpers.gv',helper);
    const app=await open('PeerCall.gv',local);
    const outer=await open('Outside.gv',client);
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),
        library:{modules:modules.map(m=>m.pin),recordEntries:[]}});
    const plan=(id,...files)=>send('givePackagePlan',{id,textDocuments:files.map(f=>f.doc)});
    const names=async(f,key)=>(await query('completion',f,key)).map(c=>c.label);
    const refs=async(f,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}})).map(r=>[r.uri,r.range.start]);
    async function target(f,key,owner,decl) {
        const loc=await query('definition',f,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
    }
    async function call(f,key,owner,decl,label,arg,index=0) {
        await target(f,key,owner,decl);
        assert.equal((await query('hover',f,key)).contents.value,'Give · '+label+' · closed');
        const help=await query('signatureHelp',f,arg);
        assert.equal(help.signatures[0].label,label);
        assert.equal(help.activeParameter,index);
        const links=await refs(f,key);
        assert.deepEqual(links,await refs(owner,decl));
        assert.deepEqual(links,[[owner.doc.uri,at(owner,decl)],[f.doc.uri,at(f,key)]]);
    }
    async function hidden(f,key,arg) {
        for(const method of ['hover','definition']) assert.equal(await query(method,f,key),null,key);
        assert.equal(await query('signatureHelp',f,arg),null);
        assert.deepEqual(await refs(f,key),[]);
        assert(!(await names(f,key)).includes(key.split('<')[0]));
    }
    async function visible(f,key,module,decl) {
        const owner=module.locations.find(s=>s.text.includes(decl));
        await target(f,key,owner,decl);
        assert.deepEqual(await refs(f,key),[[owner.doc.uri,at(owner,decl)],[f.doc.uri,at(f,key)]]);
        assert(!(await names(f,key)).some(n=>['Id','LastOr','Reading','Series'].includes(n)));
    }
    const issues=new Map();
    const save=e=>issues.set(e.uri,e.diagnostics);
    updates.on('update',save);
    try {
        const raw=await bind([lib,app,outer]);
        assert(raw.valid);
        await call(app,'Id<int>',lib,'Id<T>','int Id<int>(int x)','n);');
        assert((await names(app,'Id<int>')).includes('Id'));
        assert(!(await names(outer,'main(n)')).includes('Id'));
        // Each failure must withdraw a previously verified reference.
        for(const broken of ['namespace Plain; private int Other(int x){return x;}',
            helper.replace('T x','T x,T y'),helper.replace('return x','return bad'),helper.replace('Plain','Moved'),
            'namespace Plain; private record Box<T>{T x;} private T Id<T>(Box<T> x){return x.x;}']) {
            await change(lib,broken);
            await hidden(app,'Id<int>','n);');
            await assert.rejects(plan(raw.id,lib,app,outer),e=>e.code===-32602);
            if(broken.includes('Box<T>')) assert(issues.get(app.doc.uri).some(d=>d.code==='GV2084'));
            await change(lib,helper);
            await call(app,'Id<int>',lib,'Id<T>','int Id<int>(int x)','n);');
        }
        await change(lib,'// moved\r\n'+helper.replace('T x','T y').replace('return x','return y'));
        await call(app,'Id<int>',lib,'Id<T>','int Id<int>(int y)','n);');
        await change(outer,client.replace('main(n)','Id<int>(n)'));
        await hidden(outer,'Id<int>','n);');
        await hidden(app,'Id<int>','n);');
        await change(outer,client);
        await call(app,'Id<int>',lib,'Id<T>','int Id<int>(int y)','n);');

        const base=await open('Source.gv',series);
        const body=await open('History.gv',history);
        const use=await open('Station.gv',station);
        const view=await open('Reader.gv',display);
        assert((await bind([base,body,use,view])).valid);
        const label='Reading LastOr<Reading>(Series<Reading> samples, Reading fallback)';
        await call(use,'LastOr<Reading>',body,'LastOr<T>',label,'Reading(0)',1);
        await target(use,'Reading>(samples',use,'Reading{');
        await target(body,'values)',base,'values;');
        await change(body,history.replace('samples.values','samples.missing'));
        await hidden(use,'LastOr<Reading>','samples,Reading');
        await change(body,'// shifted 🎸\r\n'+history);
        await call(use,'LastOr<Reading>',body,'LastOr<T>',label,'samples,Reading');

        const {plain,shifted,dep,peer,before,after}=artifacts();
        await change(outer,consumer);
        const first=await bind([outer],plain);
        assert(first.valid);
        await visible(outer,'Apply(n)',plain,'Apply(int');
        assert.deepEqual(Buffer.from((await plan(first.id,outer)).bytes,'base64'),before);
        const second=await bind([outer],shifted);
        assert(second.valid);
        await visible(outer,'Apply(n)',shifted,'Apply(int');
        await assert.rejects(plan(first.id,outer),e=>e.code===-32801);
        await change(outer,consumer.replace('Apply(n)','Id<int>(n)'));
        await hidden(outer,'Id<int>','n);');
        await change(outer,consumer);
        await visible(outer,'Apply(n)',shifted,'Apply(int');

        const full=await bind([view],peer,dep);
        assert(full.valid);
        await visible(view,'Latest(n)',peer,'Latest(int');
        assert.deepEqual(Buffer.from((await plan(full.id,view)).bytes,'base64'),after);
        await assert.rejects(bind([view],peer),e=>e.code===-32602);
        await assert.rejects(bind([view],peer,{pin:{...dep.pin,sha256:plain.pin.sha256}}),e=>e.code===-32602);
        await visible(view,'Latest(n)',peer,'Latest(int');
        await change(view,display.replace('Latest(n)','LastOr<int>(n,n)'));
        await hidden(view,'LastOr<int>','n,n');
        await change(view,display);
        await visible(view,'Latest(n)',peer,'Latest(int');
        const reloaded=await bind([view],dep,peer);
        assert(reloaded.valid);
        await assert.rejects(plan(full.id,view),e=>e.code===-32801);
        await visible(view,'Latest(n)',peer,'Latest(int');
        assert.deepEqual(Buffer.from((await plan(reloaded.id,view)).bytes,'base64'),after);
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS peer helper navigation, stale source repair, private signatures, v27/v28 pins');
};
