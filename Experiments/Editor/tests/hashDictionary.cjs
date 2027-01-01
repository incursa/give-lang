// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname,'../../..');
// Eight sparse keys start at slot 16 of 17 after signed remainder
// normalization. The second insertion wraps to zero. -69 collides too.
const source = `namespace Sparse;
import FrozenCollections;
private FrozenDictionary<int,int> Build(){
    var a = AddFrozen<int,int>(StartFrozen<int,int>(),-1,0);
    var b = AddFrozen<int,int>(a,16,20);
    var c = AddFrozen<int,int>(b,-18,30);
    var d = AddFrozen<int,int>(c,33,40);
    var e = AddFrozen<int,int>(d,-35,50);
    var f = AddFrozen<int,int>(e,50,60);
    var g = AddFrozen<int,int>(f,-52,70);
    return Freeze<int,int>(AddFrozen<int,int>(g,67,80));
}
private const FrozenDictionary<int,int> Saved = Build();
public int Read(int key){return FrozenGetOr<int,int>(Saved,key,-99);}
public int Position(int key){return FrozenFind<int,int>(Saved,key);}`;

function seal(text) {
    const cwd = path.join(root,'examples/collections');
    const cli = path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
    const module = execFileSync('dotnet',[cli,'pack','FrozenCollections','FrozenDictionary.gv'],{cwd});
    assert.deepEqual(JSON.parse(module).sources,[text]);
    const sha256 = createHash('sha256').update(module).digest('hex');
    return {pin:{bytes:module.toString('base64'),sha256},view:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text}};
}

// Exercise the exact editor plan. The oracle uses insertion order and
// expected values, independently of the library's index representation.
function checked(plan,last) {
    assert.deepEqual(plan.entries,['Sparse.Position','Sparse.Read']);
    const dir = fs.mkdtempSync(path.join(root,'tmp/editor-hash.'));
    try {
        const host = path.join(root,'Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll');
        fs.writeFileSync(path.join(dir,'package.json'),Buffer.from(plan.bytes,'base64'));
        const keys = [-1,16,-18,33,-35,50,-52,67];
        const values = [0,20,30,40,50,60,70,last];
        const requests = [...keys,-69,9,-2147483648,2147483647].flatMap(key=>{
            const i = keys.indexOf(key);
            return [['Position',key,i],['Read',key,i<0 ? -99 : values[i]]];
        });
        function run(cases,limit) {
            const input = cases.map(([name,key],i)=>JSON.stringify({
                id:String(i),entry:'Sparse.'+name,args:[String(key)]
            })).join('\n')+'\n';
            const output = execFileSync('dotnet',[host,'--serve','package.json','--checked','--workers','1',
                '--iteration-limit',String(limit)],{cwd:dir,input,encoding:'utf8'});
            const rows = output.trim().split('\n').map(line=>JSON.parse(line));
            assert.deepEqual(rows.map(r=>[r.id,r.value,r.failure,r.calls]),
                cases.map(([,,expected],i)=>[String(i),String(expected),null,[]]));
        }
        run(requests,9);
        // Bucket 9 is empty. A full scan would exceed this host quota.
        run([['Read',9,-99]],1);
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}

module.exports = async function hashDictionary({updates,open,change,query,send,at}) {
    const text = fs.readFileSync(path.join(root,'examples/collections/FrozenDictionary.gv'),'utf8');
    const lib = await open('HashLibrary.gv',text);
    const app = await open('Sparse.gv',source);
    const latest = new Map();
    const watch = d=>latest.set(d.uri,d.diagnostics);
    const hover = async (doc,token)=>(await query('hover',doc,token))?.contents.value;
    const versions = files=>files.map(f=>({...f.doc}));
    async function bind(files,modules=[]) {
        const {valid,id} = await send('givePackage',{textDocuments:versions(files),library:{modules,recordEntries:[]}});
        assert(valid,JSON.stringify([...latest]));
        return (textDocuments=versions(files))=>send('givePackagePlan',{textDocuments,id});
    }
    async function target(file,token,owner,where) {
        const location = await query('definition',file,token);
        assert.equal(location?.uri,owner.doc.uri,token);
        assert.deepEqual(location.range.start,at(owner,where),token);
    }
    async function verify(owner) {
        await target(app,'FrozenFind<int',owner,'FrozenFind<K, V>');
        await target(app,'Freeze<int',owner,'Freeze<K, V>');
        assert.match(await hover(app,'FrozenGetOr<int'),/int FrozenGetOr<int,int>\(FrozenDictionary<int,int> d, int key, int fallback\) · closed/);
        const choices = await query('completion',app,'Saved,key,-99');
        assert(choices.some(c=>c.label==='FrozenGetOr'));
        assert(!choices.some(c=>c.label==='FrozenDictionary'));
        assert.doesNotMatch(JSON.stringify(choices),/\boffsets\b|\.of2?_/);
    }
    updates.on('update',watch);
    try {
        const files = [lib,app];
        const plan = await bind(files);
        await verify(lib);
        // These are source facts about the open helper, independent of how
        // any consumer or runtime represents a closed lookup.
        await target(lib,'code % width',lib,'code = (int)key');
        await target(lib,'width;',lib,'width = Count(d.offsets)');
        await target(lib,'slot]',lib,'slot = ');
        await target(lib,'offsets[slot]',lib,'offsets;');
        assert.equal(await hover(lib,'code % width'),'int code');
        assert.equal(await hover(lib,'width;'),'int width');
        assert.match(await hover(lib,'[slot]'),/one element of int\[\]/);
        assert.match(await hover(lib,'[row]'),/one element of K\[\]/);
        const original = await plan();
        checked(original,80);

        // The consumer's int specialization cannot rescue an invalid open
        // helper. The abstract key still requires explicit conversion.
        const stale = versions(files);
        await change(lib,text.replace('code % width','key % width'));
        await assert.rejects(plan(stale),e=>e.code===-32801);
        await assert.rejects(plan(),e=>e.code===-32602);
        const issue = latest.get(lib.doc.uri).find(d=>d.code==='GV2082');
        assert.deepEqual(issue?.range.start,at(lib,'key % width'));
        assert.equal(await query('definition',app,'FrozenFind<int'),null);
        assert.equal(await hover(app,'FrozenGetOr<int'),undefined);
        assert.equal(await hover(lib,'[slot]'),undefined);
        await change(lib,'// moved 🎯\r\n'+text);
        await verify(lib);
        assert.match(await hover(lib,'[slot]'),/one element of int\[\]/);

        // The sealed view starts at line zero even though the editable
        // library remains open with a new first line.
        const {pin,view} = seal(text);
        const pinned = await bind([app],[pin]);
        await verify(view);
        assert.deepEqual(await pinned(),original);
        await assert.rejects(plan(),e=>e.code===-32801);
        for (const invalid of [
            source.replace('-99','Count(Saved.offsets)'),
            source.replace('Saved = Build()','Saved = FrozenDictionary<int,int>(int[](),int[](),int[](),1,0)')
        ]) {
            await change(app,invalid);
            await assert.rejects(pinned(),e=>e.code===-32602);
            assert.match(JSON.stringify(latest.get(app.doc.uri)),/GV2090/);
            assert.equal(await query('definition',app,'FrozenFind<int'),null);
            if (invalid.includes('Saved.offsets')) {
                assert.equal(await hover(app,'offsets)'),undefined);
                assert.equal(await query('definition',app,'offsets)'),null);
            } else assert.equal(await query('signatureHelp',app,'int[]()'),null);
        }
        await change(app,source.replace('67,80','67,81'));
        await change(app,source,true);
        await verify(view);
        checked(await pinned(),81);
    } finally {
        updates.off('update',watch);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS source and pinned sparse lookups, wrapped collisions, private representation and unsaved repair');
};
