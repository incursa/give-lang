// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const {execFileSync}=require('node:child_process');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const lists=`namespace Lists;
public record Series<E>{E[] values; E[] backups; E one;}
public T[] Items<T>(Series<T> s){return s.values;}
public T Last<T>(Series<T> xs,T seed){
    T result=seed;
    foreach(T item in xs.values){result=item;}
    return result;
}
public T First<T>(Series<T> xs,T seed){
    T[] alias=xs.values;
    foreach(var take in alias){return take;}
    return seed;
}
public Series<T> Copy<T>(Series<T> xs){
    var copy=T[]();
    foreach(T row in Items<T>(xs)){copy=Append(copy,row);}
    return Series<T>(copy,copy,xs.one);
}
public int Size<U>(Series<U> ys){
    var input=Items<U>(ys);
    var output=U[]();
    foreach(var v in input){output=Append(output,v);}
    return Count(output);
}
public R Tail<R>(Series<R> input){
    var state=input;
    foreach(R each in input.values){state=Series<R>(state.values,state.backups,each);}
    return state.one;
}`;
const caller=`namespace Buyer; import Lists; private int values(int n){return n;}
public int main(int n){
    var data=Series<int>(Append(int[](),n),int[](),n);
    return Last<int>(data,n)+First<int>(data,n)+Size<int>(data)+Count(Copy<int>(data).values);
}`;
const reports=`namespace Reports; import Lists;
private record Batch<A>{A[] rows;}
private T Head<T>(Batch<T> xs,T seed){
    foreach(T entry in xs.rows){return entry;}
    return seed;
}
public int Total(int n){
    var data=Series<int>(Append(int[](),n),int[](),n);
    return Head<int>(Batch<int>(Items<int>(data)),n)+Size<int>(data);
}`;
const buyer=`namespace Orders; import Reports; public int main(int n){return Total(n);}`;

function artifacts() {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-projected-'));
    const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    function pack(name,text,version,dependency) {
        const source=name+'.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const args=dependency?['--module',dependency.file,dependency.pin.sha256]:[];
        const bytes=execFileSync('dotnet',[cli,'pack',...args,name,source],{cwd});
        assert.equal(JSON.parse(bytes).schema,'give.module.v'+version);
        const sha256=createHash('sha256').update(bytes).digest('hex');
        const file=sha256+'.json';
        fs.writeFileSync(path.join(cwd,file),bytes);
        return {text,file,pin:{sha256,bytes:bytes.toString('base64')},doc:{uri:'give-module:/'+sha256+'/0.gv.txt'}};
    }
    try {
        const lib=pack('Lists',lists,25);
        const wrapper=pack('Reports',reports,26,lib);
        fs.writeFileSync(path.join(cwd,'Orders.gv'),buyer);
        const bytes=execFileSync('dotnet',[cli,'package','--module',wrapper.file,wrapper.pin.sha256,
            '--module',lib.file,lib.pin.sha256,'Orders.gv'],{cwd});
        return {lib,wrapper,bytes,moved:pack('Lists','// shifted\r\n'+lists,25)};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function projectedForeach({session,updates,open,change,query,send,at}) {
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const refs=async(f,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}})).map(r=>[r.uri,r.range.start]);
    async function target(f,key,owner,decl) {
        const loc=await query('definition',f,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
        assert((await refs(f,key)).some(([uri,p])=>uri===owner.doc.uri && p.line===loc.range.start.line &&
            p.character===loc.range.start.character),key);
    }
    async function openSites(f) {
        await target(f,'values){result',f,'values;');
        assert.equal(await hover(f,'values){result'),'Give · T[] Series<T>.values');
        assert.equal(await hover(f,'alias){'),'Give · T[] alias · read-only iteration source from xs.values');
        await target(f,'alias){',f,'alias=xs');
        await target(f,'T row',f,'T>(Series<T> xs){');
        await target(f,'row);',f,'row in');
        await target(f,'Items<T>(xs)',f,'Items<T>(Series');
        assert.equal(await hover(f,'T row'),'Give · declared T row · read-only element of T[]');
        assert.equal(await hover(f,'var copy'),'Give · inferred T[] copy');
        assert.equal(await hover(f,'var input'),'Give · inferred U[] input');
        assert.equal(await hover(f,'input){'),'Give · U[] input · read-only iteration source from Items<U>(ys)');
        assert.equal(await hover(f,'var v'),'Give · inferred U v · read-only element of U[]');
        assert.equal(await hover(f,'Count(output)'),'Give · int Count(U[] items)');
        assert.deepEqual((await query('completion',f,'var v')).map(s=>s.label).sort(),['U','var']);
        assert.equal(await hover(f,'state.one'),'Series<R> state');
        await target(f,'one;\n}',f,'one;}');
        assert.equal((await refs(f,'Items<U>(ys)')).length,3);
    }
    const lib=await open('Projected.gv',lists);
    const app=await open('ProjectionBuyer.gv',caller);
    const wrapper=await open('Reports.gv',reports);
    const user=await open('Orders.gv',buyer);
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),
        library:{modules:modules.map(m=>m.pin),recordEntries:[]}});
    const plan=(id,...files)=>send('givePackagePlan',{id,textDocuments:files.map(f=>f.doc)});
    let issues=[];
    const save=e=>{if(e.uri===lib.doc.uri) issues=e.diagnostics;};
    updates.on('update',save);
    try {
        const source=await bind([lib,app]);
        assert(source.valid);
        await openSites(lib);
        await target(app,'values);',lib,'values;');
        const direct=await plan(source.id,lib,app);
        // The item of an open template stays U with several specializations,
        // even if the result reads the accumulator instead of returning it.
        await change(app,caller.replace('var data=', 'var unused=Size<string>(Series<string>(string[](),string[](),"")); var data='));
        await openSites(lib);
        for(const result of ['output[0]','if(Count(output)>0){output[0]}else{ys.one}']) {
            await change(lib,lists.replace('int Size<U>', 'U Size<U>').replace('Count(output);',result+';'));
            assert.equal(await hover(lib,'var v'),'Give · inferred U v · read-only element of U[]');
            assert.equal(await hover(lib,'var output'),'Give · inferred U[] output');
        }
        await change(app,caller);
        await change(lib,lists.replace('return result;', 'return (result);'));
        await openSites(lib);
        await change(lib,lists.replace('alias=xs.values','alias=xs.backups'));
        assert.match(await hover(lib,'alias){'),/from xs\.backups$/);
        await target(lib,'backups;\n',lib,'backups; E');
        for(const bad of [lists.replace('in xs.values','in xs.one'),lists.replace('output=Append','input=Append'),
            lists.replace('Items<T>(xs)','Items<int>(xs)')]) {
            await change(lib,bad);
            assert.match(await hover(lib,'T row'),/unverified/);
            assert(issues.some(d=>d.code==='GV2082'));
            assert.doesNotMatch(await hover(lib,'input){')||'',/iteration source/);
            assert.equal(await query('definition',lib,'T row'),null);
            assert.equal(await query('definition',app,'values);'),null);
            assert.deepEqual(await refs(app,'Copy<int>'),[]);
            await assert.rejects(plan(source.id,lib,app),e=>e.code===-32602);
        }
        await change(lib,'// moved 🎸\r\n'+lists);
        await openSites(lib);
        await target(app,'values);',lib,'values;');

        await change(lib,lists);
        const full=await bind([lib,wrapper,user]);
        assert(full.valid);
        await target(wrapper,'rows){',wrapper,'rows;');
        await target(wrapper,'Items<int>',lib,'Items<T>(Series');
        // Both open sources export an entry. The pinned wrapper is a
        // dependency, so compare that plan with the pinned CLI below.
        assert.equal(full.entries,2);
        const pins=artifacts();
        const selected=await bind([app],pins.lib);
        assert(selected.valid);
        await target(app,'Copy<int>',pins.lib,'Copy<T>');
        await target(app,'values);',pins.lib,'values;');
        assert.equal((await plan(selected.id,app)).bytes,direct.bytes);
        assert((await bind([app],pins.moved)).valid);
        await target(app,'values);',pins.moved,'values;');
        await change(app,caller.replace('import Lists;', ''));
        assert.equal(await query('definition',app,'Copy<int>'),null);
        assert.deepEqual(await refs(app,'values);'),[]);
        await change(app,caller);
        await target(app,'Copy<int>',pins.moved,'Copy<T>');
        await assert.rejects(plan(selected.id,app),e=>e.code===-32801);

        const chain=await bind([user],pins.wrapper,pins.lib);
        assert(chain.valid);
        await target(user,'Total(n)',pins.wrapper,'Total(int');
        assert.equal(chain.entries,1);
        assert.deepEqual(Buffer.from((await plan(chain.id,user)).bytes,'base64'),pins.bytes);
        assert(!(await query('completion',user,'Total(n)')).some(c=>['Head','Batch','Items'].includes(c.label)));
        await assert.rejects(bind([user],pins.wrapper,pins.moved),e=>e.code===-32602);
        await target(user,'Total(n)',pins.wrapper,'Total(int');
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS projected foreach, alias origins, open result types, edits and v25/v26 pins');
};
