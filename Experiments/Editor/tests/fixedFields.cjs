// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const {execFileSync}=require('node:child_process');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const store=`namespace Storage;
public record Batch<T> { int key; int[] keys; T[] values; }
public Batch<T> New<T>(int k,T v){return Batch<T>(k,Append(int[](),k),Append(T[](),v));}
public int Key<T>(Batch<T> data){return data.keys[0];}
public T Get<T>(Batch<T> data,int k,T missing){
    var result=missing;
    foreach(T row in data.values){if(data.key==k){result=row;}}
    return result;
}`;
const api=`namespace Archive;
import Storage;
private T Pick<T>(Batch<T> data,int k,T missing){
    var result=missing;
    foreach(T row in data.values){if(data.keys[0]==k){result=row;}}
    return result;
}
public char Lookup(int k){
    var data=New<char>(7,'a');
    return Pick<char>(data,k,Get<char>(data,k,'z'));
}`;
const use=`namespace Buyer;
import Archive;
import Storage;
public int main(int n){
    var data=New<char>(n,Lookup(n));
    return data.key+data.keys[0]+Key<char>(data)+(int)data.values[0];
}`;

const flags=`namespace Flags;
public record Parcel<V> { bool enabled; private int[] keys; V value; }
public Parcel<T> Wrap<T>(T v, int /* fixed */ [] ids){return Parcel<T>(true,ids,v);}
public bool Active<T>(Parcel<T> p){return p.enabled && !false;}
public int[] Keys<T>(Parcel<T> p){return p.keys;}`;
const buyer=`namespace Buyer;
import Flags;
public int Get(int n){
    var box=Wrap<char>('x',Append(int[](),n));
    return if(box.enabled){Keys<char>(box)[0]}else{(int)box.value};
}`;

function artifacts() {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-fixed-fields-'));
    const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    const run=(...args)=>execFileSync('dotnet',[cli,...args],{cwd});
    const pins=deps=>deps.flatMap(dep=>['--module',dep.file,dep.pin.sha256]);
    function write(name,text) {
        const source=name+'.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        return source;
    }
    function pack(name,text,version,...deps) {
        const bytes=run('pack',...pins(deps),name,write(name,text));
        const model=JSON.parse(bytes);
        assert.equal(model.schema,'give.module.v'+version);
        assert.deepEqual(model.sources,[text]);
        const sha256=createHash('sha256').update(bytes).digest('hex');
        const file=sha256+'.json';
        fs.writeFileSync(path.join(cwd,file),bytes);
        return {text,file,pin:{bytes:bytes.toString('base64'),sha256},doc:{uri:'give-module:/'+sha256+'/0.gv.txt'}};
    }
    try {
        const library=pack('Storage',store,29);
        const wrapper=pack('Archive',api,30,library);
        const shifted=pack('Storage','// shifted 🎸\r\n'+store,29);
        const bytes=run('package',...pins([wrapper,library]),write('Buyer',use));
        return {library,wrapper,shifted,bytes};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function fixedFields({session,updates,open,change,query,send,at}) {
    const s=await open('FieldStore.gv',store);
    const a=await open('FieldApi.gv',api);
    const u=await open('FieldUse.gv',use);
    const bind=(files,...deps)=>send('givePackage',{textDocuments:files.map(f=>f.doc),
        library:{modules:deps.map(d=>d.pin),recordEntries:[]}});
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const hints=async(f,key)=>Object.fromEntries((await query('completion',f,key)).map(c=>[c.label,c.detail]));
    async function target(f,key,owner,decl) {
        const r=await query('definition',f,key);
        assert.deepEqual([r?.uri,r?.range.start],[owner.doc.uri,at(owner,decl)],key);
        const links=await session.sendRequest('textDocument/references',{textDocument:f.doc,
            position:at(f,key),context:{includeDeclaration:true}});
        assert(links.some(l=>l.uri===r.uri && l.range.start.line===r.range.start.line &&
            l.range.start.character===r.range.start.character),key);
    }
    async function consumer(owner,wrapper) {
        await target(u,'key+',owner,'key;');
        await target(u,'keys[0]',owner,'keys;');
        await target(u,'values[0]',owner,'values;');
        await target(u,'Lookup(n)',wrapper,'Lookup(int');
        assert.equal(await hover(u,'keys[0]'),'Give · int[] Batch<char>.keys');
        assert.equal(await hover(u,'values[0]'),'Give · char[] Batch<char>.values');
        assert.deepEqual(await hints(u,'key+'),{key:'int · Batch<char> field',keys:'int[] · Batch<char> field',
            values:'char[] · Batch<char> field'});
        assert(!Object.hasOwn(await hints(u,'Lookup(n)'),'Pick'));
    }

    let diagnostics=[];
    const note=e=>{if(e.uri===s.doc.uri) diagnostics=e.diagnostics;};
    updates.on('update',note);
    try {
        assert((await bind([s,a,u])).valid);
        await consumer(s,a);
        await target(a,'keys[0]',s,'keys;');
        assert.match(await hover(a,'[0]'),/one element of int\[\]/);
        assert.equal(await hover(a,'result=row'),'T result');
        assert.equal(await hover(s,'Append(int'),'Give · int[] Append(int[] items, int value)');
        assert.equal(await hover(s,'Append(T'),'Give · T[] Append(T[] items, T value)');
        assert.equal((await query('signatureHelp',s,'Append(T')).signatures[0].label,
            'Batch<T>(int key, int[] keys, T[] values)');
        assert.deepEqual(Object.keys(await hints(s,'T> {')),['T']);
        assert.deepEqual(Object.keys(await hints(s,'int key;')),['T','int','bool']);
        for(const key of ['int[] keys','T[] values'])
            assert.deepEqual(Object.keys(await hints(s,key)),['T','int'],key);
        assert.equal(await query('definition',s,'int[] keys'),null);
        await target(s,'T[] values',s,'T> {');

        // T is unconstrained. A T store in a fixed array is invalid even before specialization.
        await change(s,store.replace('Append(int[](),k)','Append(int[](),v)'));
        assert.equal(await query('definition',a,'keys[0]'),null);
        assert.equal(await hover(u,'keys[0]'),undefined);
        assert(diagnostics.some(d=>d.code==='GV2082'));
        await change(s,store.replace('T[] values','int[] values'));
        assert.equal(await query('definition',u,'values[0]'),null);
        assert(diagnostics.some(d=>d.code==='GV2085'));
        await change(s,'// shifted 🎸\r\n'+store);
        await consumer(s,a);

        const {library,wrapper,shifted,bytes}=artifacts();
        assert((await bind([a,u],shifted)).valid);
        await target(a,'keys[0]',shifted,'keys;');
        await consumer(shifted,a);
        const linked=await bind([u],library,wrapper);
        assert(linked.valid);
        await consumer(library,wrapper);
        const plan=await send('givePackagePlan',{id:linked.id,textDocuments:[u.doc]});
        assert.deepEqual(Buffer.from(plan.bytes,'base64'),bytes);
        await assert.rejects(bind([u],shifted,wrapper),e=>e.code===-32602);
        await consumer(library,wrapper);

        await send('givePackage',{textDocuments:[]});
        await change(s,flags);
        await change(u,buyer);
        assert((await bind([s,u])).valid);
        await target(u,'enabled)',s,'enabled;');
        assert.equal(await hover(u,'enabled)'),'Give · bool Parcel<char>.enabled');
        assert.equal(await hover(u,'Keys<char>'),'Give · int[] Keys<char>(Parcel<char> p) · closed');
        assert.equal(await hover(s,'bool enabled'),'Give · bool · fixed Boolean field');
        assert.deepEqual(Object.keys(await hints(s,'bool enabled')),['V','int','bool']);
        assert.deepEqual(Object.keys(await hints(s,'int[] keys')),['V','int']);
        assert.deepEqual(Object.keys(await hints(s,'int /* fixed */')),['T','int']);
        assert.equal((await query('signatureHelp',s,'true,ids')).signatures[0].label,
            'Parcel<T>(bool enabled, int[] keys, T value)');

        await change(s,flags.replace('bool enabled','bool /* scalar? */ [] enabled'));
        assert.equal(await query('definition',u,'enabled)'),null);
        assert(diagnostics.some(d=>d.code==='GV2085'));
        assert.deepEqual(Object.keys(await hints(s,'bool /* scalar?')),['V','int']);
        assert.match(await hover(s,'enabled;'),/unverified/);
        await change(s,flags.replace('bool enabled','private bool enabled'));
        await change(u,buyer.replace('box.enabled','Active<char>(box)'));
        assert.deepEqual(Object.keys(await hints(s,'bool enabled')),['V','int','bool']);
        assert.deepEqual(Object.keys(await hints(u,'value}')),['value']);
        await target(s,'enabled &&',s,'enabled;');
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS fixed integer and Boolean fields, open guards, distinct payloads and sealed v29/v30 navigation');
};
