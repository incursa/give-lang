// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname,'../../..');
const letters = `namespace Letters;
import FrozenCollections;
private const FrozenDictionary<char,int> Table =
    Freeze<char,int>(AddFrozen<char,int>(AddFrozen<char,int>(StartFrozen<char,int>(),'A',10),'C',30));
public int Score(char letter){
    var adjusted=ReplaceFrozen<char,int>(Table,'A',20);
    return FrozenGetOr<char,int>(adjusted,letter,-1);
}`;
const tags = `namespace Tags;
import FrozenCollections;
private const FrozenDictionary<int,string> Names =
    Freeze<int,string>(AddFrozen<int,string>(StartFrozen<int,string>(),17,"first"));
public string Label(int number){
    return FrozenGetOr<int,string>(Names,number,"missing");
}`;

// Use the reviewed module's bytes and virtual source. The open library file
// remains a different version and must never supply locations for the pin.
// The preceding templateImports and checkedConstants checks build the CLI
// and RequestHost. Use those same binaries for the editor comparison.
function checkPackage(source,baseline) {
    const dir = fs.mkdtempSync(path.join(root,'tmp/editor-frozen-dict.'));
    try {
        const cli = path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
        for (const [name,text] of [['FrozenDictionary.gv',source],['Letters.gv',letters],['Tags.gv',tags]])
            fs.writeFileSync(path.join(dir,name),text);
        fs.copyFileSync(path.join(root,'examples/collections/FrozenDictionary.gv.json'),path.join(dir,'FrozenDictionary.gv.json'));
        const run = (...args)=>execFileSync('dotnet',[cli,...args],{cwd:dir});
        const raw = run('pack','FrozenCollections','FrozenDictionary.gv');
        assert.equal(JSON.parse(raw).schema,'give.module.v15');
        const sha256 = createHash('sha256').update(raw).digest('hex');
        fs.writeFileSync(path.join(dir,'module.json'),raw);
        const plan = run('package','--module','module.json',sha256,'Letters.gv','Tags.gv');
        assert.deepEqual(plan,run('package','FrozenDictionary.gv','Letters.gv','Tags.gv'));
        const bytes = Buffer.from(baseline.bytes,'base64');
        assert.deepEqual(bytes,plan);
        // Exercise only the test's editor artifact. A scan would exhaust
        // the zero iteration budget even for the first key in a dense table.
        const host = path.join(root,'Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll');
        fs.writeFileSync(path.join(dir,'app.json'),bytes);
        const cases = [['Letters.Score','A','20'],['Letters.Score','B','-1'],['Letters.Score','C','30'],
            ['Tags.Label','17','first'],['Tags.Label','-2147483648','missing']];
        const input = cases.map(([entry,arg],i)=>JSON.stringify({id:String(i),entry,args:[arg]})).join('\n')+'\n';
        const lines = execFileSync('dotnet',[host,'--serve','app.json','--workers','1','--checked','--iteration-limit','0'],
            {cwd:dir,input,encoding:'utf8'}).trim().split('\n').map(line=>JSON.parse(line));
        assert.deepEqual(lines.map(x=>[x.id,x.value,x.failure]),cases.map((x,i)=>[String(i),x[2],null]));
        return {pin:{sha256,bytes:raw.toString('base64')},
            view:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text:source}};
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}

module.exports = async function frozenDictionary({updates,open,change,query,send,at}) {
    const source = fs.readFileSync(path.join(root,'examples/collections/FrozenDictionary.gv'),'utf8');
    const lib = await open('FrozenDictionary.gv',source);
    const first = await open('Letters.gv',letters);
    const second = await open('Tags.gv',tags);
    const latest = new Map();
    const save = d=>latest.set(d.uri,d.diagnostics);
    const hover = async (f,t)=>(await query('hover',f,t))?.contents.value;
    const labels = async (f,t)=>(await query('completion',f,t)).map(c=>c.label);
    async function target(f,t,owner,decl) {
        const location = await query('definition',f,t);
        assert.equal(location?.uri,owner.doc.uri,t);
        assert.deepEqual(location.range.start,at(owner,decl),t);
    }
    const versions = files=>files.map(f=>({...f.doc}));
    async function bind(files,modules=[]) {
        const result = await send('givePackage',{textDocuments:versions(files),library:{modules,recordEntries:[]}});
        assert(result.valid,JSON.stringify([...latest]));
        return (textDocuments=versions(files))=>send('givePackagePlan',{textDocuments,id:result.id});
    }
    async function clients(owner) {
        await target(first,'FrozenDictionary<char',owner,'FrozenDictionary<K, V> {');
        await target(first,'Freeze<char',owner,'Freeze<K, V>');
        await target(first,'FrozenGetOr<char',owner,'FrozenGetOr<K, V>');
        await target(second,'FrozenGetOr<int',owner,'FrozenGetOr<K, V>');
        assert.match(await hover(first,'FrozenGetOr<char'),/int FrozenGetOr<char,int>\(FrozenDictionary<char,int> d, char key, int fallback\)/);
        assert.match(await hover(second,'FrozenGetOr<int'),/string FrozenGetOr<int,string>\(FrozenDictionary<int,string> d, int key, string fallback\)/);
        const proposals = await query('completion',first,'adjusted,letter');
        assert(proposals.some(c=>c.label==='Freeze'));
        assert(!proposals.some(c=>c.label==='FrozenDictionary'));
        assert.doesNotMatch(JSON.stringify(proposals),/\boffsets\b|\.of2?_|Column(Get|Set|Count)\./);
    }
    updates.on('update',save);
    try {
        const files = [lib,first,second];
        const plan = await bind(files);
        const baseline = await plan();
        const artifact = checkPackage(source,baseline);
        await clients(lib);
        await target(lib,'key;',lib,'key) {');
        await target(lib,'offsets[code',lib,'offsets;');
        assert.equal(await hover(lib,'key;'),'K key');
        assert.match(await hover(lib,'int)key'),/signed 32-bit integer/);
        assert.equal(await query('definition',lib,'int[] offsets'),null);
        assert.equal(await query('definition',lib,'int)key'),null);
        assert.equal(await hover(lib,'code <'),'int code');
        assert.equal(await hover(lib,'offsets = int'),'int[] offsets');
        assert.equal(await hover(lib,'offsets[code'),'Give · int[] FrozenDictionary<K,V>.offsets');
        assert.match(await hover(lib,'Count(d.offsets)'),/int Count\(int\[\] items\)/);
        assert.match(await hover(lib,'ReplaceAt(offsets'),/int\[\] ReplaceAt\(int\[\] items, int index, int value\)/);
        assert.match(await hover(lib,'[code -'),/one element of int\[\]/);
        assert.match(await hover(lib,'[i] =='),/one element of K\[\]/);
        assert.match(await hover(lib,'[index] }'),/one element of V\[\]/);
        assert.deepEqual(await labels(lib,'int[] offsets'),['K','V','int']);

        const stale = versions(files);
        await change(lib,source.replace('(int)key','(int)absent'));
        await assert.rejects(plan(stale),e=>e.code===-32801);
        await assert.rejects(plan(),e=>e.code===-32602);
        assert(latest.get(lib.doc.uri).length);
        assert.equal(await hover(lib,'[code -'),undefined);
        assert.notEqual(await hover(lib,'code <'),'int code');
        assert.equal(await hover(first,'FrozenGetOr<char'),undefined);
        assert.equal(await query('definition',second,'FrozenGetOr<int'),null);
        await change(lib,'// moved 🎸\r\n'+source.replace('return d.keys[index];',
            'var selected = d.keys[index]; return selected;'));
        await change(lib,'',true);
        await clients(lib);
        assert.equal(await hover(lib,'selected;'),'K selected');
        assert.equal(await hover(lib,'code <'),'int code');

        const pinned = await bind([first,second],[artifact.pin]);
        await clients(artifact.view);
        assert.deepEqual(await pinned(),baseline);
        await change(first,letters.replace('letter,-1','letter,Count(adjusted.offsets)'));
        assert.equal(await query('definition',first,'offsets)'),null);
        assert.equal(await hover(first,'offsets)'),undefined);
        assert(!(await labels(first,'offsets)')).includes('offsets'));
        assert.match(JSON.stringify(latest.get(first.doc.uri)),/GV2090/);
        await assert.rejects(pinned(),e=>e.code===-32602);
        await change(first,letters);
        await change(second,tags.replaceAll('<int,string>','<long,string>').replace('int number','long number').replace('17,','17L,'));
        assert.equal(await query('definition',second,'FrozenGetOr<long'),null);
        assert.match(JSON.stringify(latest.get(second.doc.uri)),/GV2091/);
        await change(second,tags);
        await clients(artifact.view);
        assert.deepEqual(await pinned(),baseline);
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS frozen dictionary source and v15 imports, open keys and offsets, privacy, repair and CLI parity');
};
