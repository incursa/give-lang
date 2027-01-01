// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {execFileSync}=require('node:child_process');
const {createHash}=require('node:crypto');
const fs=require('node:fs');
const path=require('node:path');

const root=path.resolve(__dirname,'../../..');
const buyer=`namespace Buyer;
import Collections;
private record Rate { int cents; requires Valid; }
private bool Valid(int cents){return cents>0;}
public int Charge(char key,int price){
    var d=Add<char, /* 🎸 */ int>(Empty<char,int>(),key,price);
    var copy=Replace<char,int>(d,key,price);
    var wanted=KeyAt<char,int>(copy,0);
    var amount=ValueAt<char,int>(copy,0);
    return if(ContainsKey<char,int>(d,wanted)){
        GetOr<char,int>(d,wanted,-1) + amount
    }else{Size<char,int>(copy)};
}
public int Sale(string name,int n){
    var rates=Add<string,Rate>(Empty<string,Rate>(),name,Rate(n));
    return GetOr<string,Rate>(rates,name,Rate(1)).cents;
}`;

// Supply an actual sealed library to the language server. Its diagnostic
// source names have no authority to identify files on disk.
function seal(library) {
    fs.mkdirSync(path.join(root,'tmp'),{recursive:true});
    const dir=fs.mkdtempSync(path.join(root,'tmp/editor-pair.'));
    try {
        fs.writeFileSync(path.join(dir,'Dictionary.gv'),library);
        fs.writeFileSync(path.join(dir,'Dictionary.gv.json'),JSON.stringify({schema:'give.project.v3',source:'Dictionary.gv'}));
        const cli=path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
        const bytes=execFileSync('dotnet',[cli,'pack','Collections','Dictionary.gv'],{cwd:dir});
        assert.equal(JSON.parse(bytes).schema,'give.module.v15');
        const sha256=createHash('sha256').update(bytes).digest('hex');
        return {pin:{sha256,bytes:bytes.toString('base64')},
            view:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text:library}};
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}

module.exports=async function dictionary({session,updates,open,change,query,send,at}) {
    const source=fs.readFileSync(path.join(root,'examples/collections/Dictionary.gv'),'utf8');
    const lib=await open('Dictionary.gv',source);
    const use=await open('BuyerPairs.gv',buyer);
    const other=await open('NoImport.gv','namespace Separate; public int Read(){return 14;}');
    const second=await open('Echo.gv',`namespace Again;
import Collections;
public int Echo(int n){return ValueAt<int,int>(Add<int,int>(Empty<int,int>(),1,n),0);}`);
    const latest=new Map();
    const listen=d=>latest.set(d.uri,d.diagnostics);
    const bind=(files,modules=[])=>send('givePackage',{textDocuments:files.map(f=>f.doc),library:{modules,recordEntries:[]}});
    const hover=async (file,t)=>(await query('hover',file,t))?.contents.value;
    const refs=(file,t)=>session.sendRequest('textDocument/references',{textDocument:file.doc,
        position:at(file,t),context:{includeDeclaration:true}});
    async function proposals(file,t) {
        const items=await query('completion',file,t);
        assert.doesNotMatch(JSON.stringify(items),/\.of2?_|G\d+_Dictionary_|Array_(char|int)|Column(Get|Append|Set|Count)\./);
        return Object.fromEntries(items.map(c=>[c.label,c.detail]));
    }
    async function target(file,t,owner,decl) {
        const location=await query('definition',file,t);
        assert.equal(location?.uri,owner.doc.uri,t);
        assert.deepEqual(location?.range.start,at(owner,decl),t);
    }
    async function consumer(owner) {
        assert.equal(await hover(use,'Add<char,'),'Give · Dictionary<char,int> Add<char,int>(Dictionary<char,int> d, char key, int item) · closed');
        assert.equal(await hover(use,'wanted='),'char wanted');
        assert.equal(await hover(use,'amount='),'int amount');
        assert.match(await hover(use,'char, /*'),/char · type argument K of Add<K,V>/);
        assert.match(await hover(use,'int>(Empty<char'),/int · type argument V of Add<K,V>/);
        assert.match(await hover(use,'GetOr<string'),/Rate GetOr<string,Rate>\(Dictionary<string,Rate> d, string key, Rate fallback\)/);
        assert.equal(await hover(use,'cents;\n'),'Give · int Rate.cents');
        await target(use,'Rate>(Empty',use,'Rate {');
        await target(use,'cents;\n',use,'cents; requires');
        await target(use,'KeyAt<char',owner,'KeyAt<K');
        await target(second,'ValueAt<int',owner,'ValueAt<K');
        assert.equal((await query('signatureHelp',second,'1,n)')).activeParameter,1);
        for (const t of ['char, /*','int>(Empty<char','Rate>(Empty']) {
            const slots=await proposals(use,t);
            assert.equal(slots.Dictionary,'Imported record Dictionary<K,V>');
            assert(slots.char && slots.string && slots.Rate && !slots['K,V'] && !slots.K && !slots.key,t);
        }
        const expressions=await proposals(use,'key,price);');
        assert(!expressions.Dictionary && expressions.Add);
        assert.doesNotMatch(JSON.stringify(expressions),/\b(keys|values)\b/);
        const help=await query('signatureHelp',use,'key,price);');
        assert.equal(help.activeParameter,1);
        assert.match(help.signatures[0].label,/char key, int item/);
    }
    async function privateAccess() {
        await change(use,buyer.replace('+ amount','+ Count(d.keys)'));
        assert.equal(await query('definition',use,'keys)'),null);
        assert.equal(await hover(use,'keys)'),undefined);
        assert(!(await proposals(use,'keys)')).keys);
        assert.match(JSON.stringify(latest.get(use.doc.uri)),/GV2090/);
        await change(use,buyer.replace('Empty<char,int>()','Dictionary<char,int>(char[](),int[]())'));
        assert.equal(await query('signatureHelp',use,'char[]()'),null);
        assert.equal(await hover(use,'Dictionary<char'),undefined);
        assert.match(JSON.stringify(latest.get(use.doc.uri)),/GV2090/);
        await change(use,buyer);
    }
    updates.on('update',listen);
    try {
        const nested=await open('Nested.gv',`namespace Nested;
private record Duo<A,B> { A fst; B snd; }
private B Right<A,B>(Duo<A,B> pair) { return pair.snd; }
public int Echo(int n){
    var pair = Duo<bool,int>(true,n);
    var both = Duo<Duo<int,bool>,Duo<bool,int>>(Duo<int,bool>(n,true),pair);
    return Right<Duo<int,bool>, /* 🎯 */ Duo<bool,int>>(both).snd;
}`);
        assert((await bind([nested])).valid,JSON.stringify([...latest]));
        for (const [t,type] of [['Duo<int,bool>, /*','Duo<int,bool>'],['Duo<bool,int>>(both)','Duo<bool,int>']]) {
            assert.equal(await hover(nested,t),`Give · record ${type} · closed`);
            await target(nested,t,nested,'Duo<A,B> {');
        }
        assert.equal(await hover(nested,'Right<Duo'),
            'Give · Duo<bool,int> Right<Duo<int,bool>,Duo<bool,int>>(Duo<Duo<int,bool>,Duo<bool,int>> pair) · closed');
        await send('givePackage',{textDocuments:[]});
        const local=await bind([lib,use,other,second]);
        assert(local.valid,JSON.stringify([...latest]));
        await consumer(lib);
        assert(!(await proposals(other,'14;')).Dictionary);
        assert.deepEqual(Object.keys(await proposals(lib,'K[] keys')),['K','V','int']);
        await target(lib,'K[] keys',lib,'K, V> {');
        await target(lib,'V[] values',lib,'V> {');
        await target(lib,'K[]()',lib,'K, V>()');
        await target(lib,'V[]()',lib,'V>()');
        await target(lib,'V GetOr',lib,'V>(Dictionary<K, V> d, K key, V fallback)');
        assert.equal(await hover(lib,'keys[i]'),'Give · K[] Dictionary<K,V>.keys');
        assert.equal(await hover(lib,'values[index]'),'Give · V[] Dictionary<K,V>.values');
        assert.match(await hover(lib,'[i] =='),/one element of K\[\]/);
        assert.match(await hover(lib,'[index]'),/one element of V\[\]/);
        assert.match(await hover(lib,'Find<K, V>(d, key)'),/open forwarding/);
        assert.deepEqual(Object.keys(await proposals(lib,'K, V>(d, key)')),['K']);
        assert.deepEqual(Object.keys(await proposals(lib,'V>(d, key)')),['V']);
        assert.deepEqual((await refs(lib,'V[] values')).map(x=>x.range.start),[at(lib,'V> {'),at(lib,'V[] values')]);

        const inside=await proposals(lib,'keys[i]');
        assert(inside.keys && inside.values);
        assert.match((await query('signatureHelp',lib,'K[]()')).signatures[0].label,/K\[\] keys, V\[\] values/);
        await privateAccess();

        // An unsaved public field is available by itself. The remaining
        // private field still prevents construction in the consumer.
        await change(lib,source.replace('private V[] values','V[] values'));
        await change(use,buyer.replace('+ amount','+ Count(d.values)'));
        assert.equal(await hover(use,'values)'),'Give · int[] Dictionary<char,int>.values');
        await target(use,'values)',lib,'values;');
        assert((await refs(use,'values)')).some(r=>r.uri===lib.doc.uri));
        const members=await proposals(use,'values)');
        assert.equal(members.values,'int[] · Dictionary<char,int> field');
        assert(!members.keys && !(await proposals(use,'key,price);')).Dictionary);
        await change(lib,source);
        assert.equal(await hover(use,'values)'),undefined);
        assert.equal(await query('definition',use,'values)'),null);
        await change(use,buyer);
        await change(lib,source.replace('d.keys[i]','d.absent[i]'));
        assert.equal(await query('definition',use,'KeyAt<char'),null);
        assert.equal(await hover(use,'Add<char,'),undefined);
        assert(latest.get(lib.doc.uri).length);
        await change(lib,'// moved 🎯\r\n'+source);
        await change(lib,source,true);
        await consumer(lib);

        const {pin,view}=seal(source);
        const pinned=await bind([use,second],[pin]);
        assert(pinned.valid,JSON.stringify([...latest]));
        await consumer(view);
        await privateAccess();
        await change(use,buyer.replace('Rate(n)','n'));
        assert.equal(await query('definition',use,'KeyAt<char'),null);
        assert.equal(await hover(use,'Add<char,'),undefined);
        assert(latest.get(use.doc.uri).length);
        await change(use,`namespace Buyer;
import Collections;
private record Rate { int cents; }
public int Price(int x){return Find<Rate,int>(Empty<Rate,int>(),Rate(x));}`);
        assert.equal(await query('definition',use,'Find<Rate'),null);
        assert.match(JSON.stringify(latest.get(use.doc.uri)),/GV2089/);
        await change(use,buyer);
        await consumer(view);
        await send('givePackage',{textDocuments:[]});
        assert.equal(await query('definition',use,'KeyAt<char'),null);
        console.log('PASS paired type parameters, source and pinned imports, distinct fields, signatures and stale edits');
    } finally {
        updates.off('update',listen);
        await send('givePackage',{textDocuments:[]});
    }
};
