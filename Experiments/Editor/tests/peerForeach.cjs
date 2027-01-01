// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const {execFileSync}=require('node:child_process');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const series='namespace Streams; public record Series<E>{E[] values; E[] backup;}';
const project='namespace History; import Streams; private record Point {int amount;} private A[] Items<A>(Series<A> data){return data.values;}';
const fold=`namespace History;
private T Last<T>(Series<T> xs, T seed,bool take){
    T[] alias=Items<T>(xs);
    var result=seed;
    foreach(T row in alias){if(take){result=row;}else{result=seed;}}
    return result;
}`;
const use=`namespace History;
public int Latest(int n){
    var xs=Series<Point>(Append(Point[](),Point(n)),Point[]());
    Point[] view=xs.values;
    var seen=Point(-1);
    foreach(Point entry in view){seen=entry;}
    return Last<Point>(xs,seen,true).amount;
}
private record Extra{int amount;}
public int Other(int n){return Extra(Last<int>(Series<int>(int[](),int[]()),n,false)).amount;}`;

// Pack the projection owner twice. A changed source moves the definition
// and changes its read-only URI even with identical public signatures.
function pack(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-peer-foreach-'));
    try {
        const source='Streams.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const bytes=execFileSync('dotnet',[cli,'pack','Streams',source],{cwd});
        const sha256=createHash('sha256').update(bytes).digest('hex');
        return {text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},sha256,bytes:bytes.toString('base64')};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function peerForeach({session,updates,open,change,query,send,at}) {
    const s=await open('StreamTemplate.gv',series);
    const p=await open('Projection.gv',project);
    const f=await open('Accumulate.gv',fold);
    const u=await open('Readings.gv',use);
    const bind=(files,...pins)=>send('givePackage',{textDocuments:files.map(x=>x.doc),
        library:{modules:pins.map(({bytes,sha256})=>({bytes,sha256})),recordEntries:[]}});
    const hover=async(file,key)=>(await query('hover',file,key))?.contents.value;
    const refs=async(file,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:file.doc,position:at(file,key),context:{includeDeclaration:true}})).map(r=>[r.uri,r.range.start]);
    async function target(file,key,owner,decl) {
        const r=await query('definition',file,key);
        assert.deepEqual([r?.uri,r?.range.start],[owner.doc.uri,at(owner,decl)],key);
    }
    async function checked(owner) {
        await target(f,'Items<T>',p,'Items<A>');
        await target(p,'values;',owner,'values;');
        await target(u,'Last<Point>',f,'Last<T>');
        await target(f,'row;}',f,'row in');
        await target(f,'T row',f,'T>(Series');
        assert.equal(await hover(f,'result=row'),'T result');
        assert.equal(await hover(f,'alias){'),'Give · T[] alias · read-only iteration source from Items<T>(xs)');
        assert.equal((await refs(f,'result=row')).length,4);
        assert.equal(await hover(u,'Point entry'),'Give · declared Point entry · read-only element of Point[]');
        assert.equal(await hover(u,'Point[] view'),'Give · Point[] · immutable array');
        assert.equal(await hover(u,'Point[]()'),'Give · Point[] · empty immutable array');
        assert.equal(await hover(u,'Point>(xs'),'Give · record Point · closed');
        assert.equal(await hover(u,'Point(n)'),'Give · Point(int amount)');
        const points=[[p.doc.uri,at(p,'Point {')],...[...u.text.matchAll(/\bPoint\b/g)].map(m=>[u.doc.uri,at(u,u.text,m.index)])];
        for (const key of ['Point entry','Point[] view','Point>(xs','Point(n)']) {
            await target(u,key,p,'Point {');
            assert.deepEqual(await refs(u,key),points);
        }
        assert.deepEqual(await refs(p,'Point {'),points);
        assert.deepEqual(await refs(p,'amount;'),[[p.doc.uri,at(p,'amount;')],[u.doc.uri,at(u,'amount;')]]);
    }
    const issues=new Map();
    const note=e=>issues.set(e.uri,e.diagnostics);
    updates.on('update',note);
    try {
        assert((await bind([s,p,f,u])).valid);
        await checked(s);
        await change(f,fold.replace('T[] alias=Items<T>(xs)','var alias=xs.values').replace('else{result=seed;}',''));
        await target(f,'values;',s,'values;');
        assert.equal(await hover(f,'result=row'),'T result');
        assert.equal(await hover(f,'alias){'),'Give · T[] alias · read-only iteration source from xs.values');
        const hidden=project.replace('private A[]','private record Box<A>{A[] values;} private A[]').replace('Series<A>','Box<A>');
        await change(f,fold);
        for(const [file,broken,code] of [[p,hidden,'GV2084'],[p,project.replace('data.values','data.missing'),'GV2082'],
            [f,fold.replace('if(take)','if(row)'),'GV2082']]) {
            await change(file,broken);
            assert.equal(await query('definition',f,'Items<T>'),null);
            assert.equal(await query('definition',u,'Point entry'),null);
            assert.deepEqual(await refs(u,'Point entry'),[]);
            assert.match(await hover(u,'Point entry'),/unverified/);
            assert([...issues.values()].some(ds=>ds.some(d=>d.code===code)),code);
            await change(file,'// moved 🎸\r\n'+(file===p?project:fold));
            await checked(s);
        }
        // Array-only sites still need the concrete owner when no record
        // template is visible. Extra.amount must not merge with Point.amount.
        await change(p,'namespace History; private record Point {int amount;}');
        await change(f,fold.replace('Series<T> xs','T[] xs').replace('Items<T>(xs)','xs'));
        await change(u,use.replace('Series<Point>(Append(Point[](),Point(n)),Point[]())','Append(Point[](),Point(n))')
            .replace('xs.values','xs').replace('Series<int>(int[](),int[]())','int[]()'));
        assert((await bind([p,f,u])).valid);
        assert.equal(await hover(f,'alias){'),'Give · T[] alias · read-only iteration source from xs');
        assert.deepEqual(await refs(u,'amount;'),[[p.doc.uri,at(p,'amount;')],[u.doc.uri,at(u,'amount;')]]);
        await change(p,project);
        await change(f,fold);
        await change(u,use);

        const a=pack(series), b=pack('// moved\r\n'+series);
        const files=[p,f,u];
        const first=await bind(files,a);
        assert(first.valid);
        await checked(a);
        assert((await bind(files,b)).valid);
        await assert.rejects(send('givePackagePlan',{id:first.id,textDocuments:files.map(x=>x.doc)}),e=>e.code===-32801);
        await assert.rejects(bind(files,{...a,sha256:b.sha256}),e=>e.code===-32602);
        await checked(b);
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS peer foreach record bindings, guarded accumulator, hidden signatures, shifted owners and pins');
};
