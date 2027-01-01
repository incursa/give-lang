// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

// Reuse the CLI built in templateImports. Bind exactly the checked bytes
// and compare against the same application compiled with the library source.
function sealedLibrary(library,client) {
    const root = path.resolve(__dirname,'../../..');
    const dir = fs.mkdtempSync(path.join(root,'tmp/editor-arrays.'));
    try {
        const cli = path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
        const compile = (...args) => execFileSync('dotnet',[cli,...args],{cwd:dir});
        fs.writeFileSync(path.join(dir,'Tools.gv'),library);
        fs.writeFileSync(path.join(dir,'Buyer.gv'),client);
        fs.writeFileSync(path.join(dir,'Tools.gv.json'),JSON.stringify({schema:'give.project.v3',source:'Tools.gv'}));
        const raw = compile('pack','Tools','Tools.gv');
        const sha256 = createHash('sha256').update(raw).digest('hex');
        fs.writeFileSync(path.join(dir,'Tools.json'),raw);
        const plan = compile('package','--module','Tools.json',sha256,'Buyer.gv');
        assert.deepEqual(plan,compile('package','Tools.gv','Buyer.gv'));
        return {plan,pin:{sha256,bytes:raw.toString('base64')},
            view:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text:library}};
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}

module.exports = async function arrays({session, updates, open, change, query, send, at}) {
    const latest = new Map();
    const save = d => latest.set(d.uri, d.diagnostics);
    const hover = async (f,token) => (await query('hover',f,token))?.contents.value;
    const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
    async function target(f,token,owner,where) {
        const location = await query('definition',f,token);
        assert.equal(location?.uri,owner.doc.uri,token);
        assert.deepEqual(location.range.start,at(owner,where),token);
    }
    async function hints(f,token) {
        const choices = await query('completion',f,token);
        assert.doesNotMatch(JSON.stringify(choices),/\.of_|G\d+_Shelf_|Array_(int|Rate)|Column(Get|Count|Append|Set)\./);
        return Object.fromEntries(choices.map(x=>[x.label,x.detail]));
    }
    const source = `namespace Costs;
private const int[] Base=Append(int[](),7);
private int[] Add(int[] prior,int amount){return Append(prior,amount);}
public int main(int n){
    var grown=Add(Base,n);
    var newer=ReplaceAt(grown,0,n);
    return newer[^1]+Count(grown)+Base[0]+Utf8("x")[0]+Count(SplitLines("x"));
}`;
    const rates = `namespace Costs;
private record Rate { int cents; }
public int main(int n) {
    var rows=Append(Rate /* 🎸 */ [ ](),Rate(n));
    return rows[0].cents;
}`;
    const library = `namespace Tools;
public record Shelf<E> { E /* 🎸 */ [] data; }
public Shelf<X> Begin<X>(){return Shelf<X>(X[]());}
public Shelf<A> Grow<A>(Shelf<A> xs,A item){return Shelf<A>(Append(xs.data,item));}
public B Get<B>(Shelf<B> rows,int n,B fallback){
    return if(n<0){fallback}else{if(n<Count(rows.data)){rows.data[n]}else{fallback}};
}
public Shelf<C> Edit<C>(Shelf<C> xs,int n,C item){return Shelf<C>(ReplaceAt(xs.data,n,item));}
public D[] Copy<D>(D[] items){return items;}`;
    const client = `namespace Inventory;
import Tools;
private const Shelf<int> Saved=Grow<int>(Begin<int>(),7);
public int Price(int n){
    var updated=Edit<int>(Saved,0,n);
    return Get<int>(updated,0,-1)+Saved.data[0]+Count(updated.data)+Copy<int>(updated.data)[0];
}`;
    updates.on('update',save);
    try {
        const file = await open('List.gv',source,true);
        const describe = () => send('profile',{textDocument:file.doc,describeEntry:true,
            expectedManifest:JSON.stringify({schema:'give.project.v3',source:'List.gv'})});
        assert.equal((await describe()).output,'int');
        assert.equal(await hover(file,'Base,n'),'Give · 1 element · const int[] Base');
        assert.match(await hover(file,'int[]()'),/int\[\] · empty immutable array/);
        assert.equal(await hover(file,'Add(Base'),'Give · int[] Add(int[] prior, int amount)');
        assert.equal(await hover(file,'prior,amount'),'int[] prior');
        assert.equal(await hover(file,'Append(prior'),'Give · int[] Append(int[] items, int value)');
        assert.equal(await hover(file,'grown,0'),'int[] grown');
        assert.equal(await hover(file,'newer[^'),'int[] newer');
        assert.equal(await hover(file,'Count(grown'),'Give · int Count(int[] items)');
        assert.equal(await hover(file,'Count(Split'),'Give · int Count(lines value)');
        assert.match(await hover(file,'[^1]'),/one element of int\[\]/);
        assert.match(await hover(file,'^1]'),/last element/);
        assert.match(await hover(file,'[0]+Count(Split'),/one byte/);
        assert.match(await hover(file,'[0]+Utf8'),/one element of int\[\]/);
        const signature = await query('signatureHelp',file,'0,n);');
        assert.equal(signature.activeParameter,1);
        assert.equal(signature.signatures[0].label,'int[] ReplaceAt(int[] items, int index, int value)');
        const operations = await hints(file,'ReplaceAt(grown');
        assert(operations.Append && operations.Count);
        assert.equal(operations.ReplaceAt,signature.signatures[0].label);
        assert(!(await hints(file,'^1]'))['..']);
        await change(file,source.replace('newer[^1]','newer.c0'));
        assert.equal(await query('definition',file,'c0+'),null);
        assert.equal((await hints(file,'c0+')).c0,undefined);
        assert.equal(latest.get(file.doc.uri)[0].code,'MS5100');
        await change(file,source.replace('Append(int[](),7)','Append(int[](),false)'));
        await assert.rejects(describe(),e=>e.code===-32803);
        assert(latest.get(file.doc.uri).length);
        assert.doesNotMatch(await hover(file,'Base,n'),/element/);
        assert.equal(await hover(file,'[^1]'),undefined);
        assert.equal(await hover(file,'Count(grown'),'Give · int Count(lines | T[] items)');
        await change(file,source.replace('Append(int[](),7)','Append(Append(int[](),7),9)'));
        await change(file,source,true);
        assert.equal(await hover(file,'Base,n'),'Give · 2 elements · const int[] Base');
        await change(file,'namespace Costs; private int Append(int row,int n){return row+n;} public int main(int n){return Append(n,n);}');
        assert.equal(await hover(file,'Append(n,n)'), 'Give · int Append(int row, int n)');
        await target(file,'Append(n,n)',file,'Append(int');
        await change(file,source.replace('Append(int[](),7)','int[]()'));
        assert.equal(await hover(file,'Base,n'),'Give · 0 elements · const int[] Base');
        // Layout-like names are valid source names. The user field is visible
        // only on its real record, never on the array that shares its spelling.
        await change(file,`namespace Costs;
private record Array_int { int c0; }
public int main(int n) {
    var nums=Append(int[](),n);
    var actual=Array_int(n);
    return nums[0]+actual.c0;
}`);
        assert.equal((await describe()).output,'int');
        assert.equal(await hover(file,'nums[0]'),'int[] nums');
        assert.equal(await hover(file,'actual.c0'),'Array_int actual');
        await target(file,'c0;\n',file,'c0; }');

        await change(file,rates);
        assert.equal((await describe()).output,'int');
        await target(file,'Rate /*',file,'Rate {');
        await target(file,'cents;\n',file,'cents; }');
        assert.equal(await hover(file,'rows[0]'),'Rate[] rows');
        assert.equal(await hover(file,'cents;\n'),'Give · int Rate.cents');
        assert.equal((await hints(file,'cents;\n')).cents,'int · Rate field');

        await change(file,`namespace Costs;
private record Rate { int cents; }
private T[] Extend<T>(T[] rows,T item){return Append(rows,item);}
private V Last<V>(V[] rows){return rows[^1];}
public int main(int n){
    return Last<int>(Extend<int>(int[](),n))+Last<Rate>(Extend<Rate>(Rate[](),Rate(n))).cents;
}`);
        assert.equal((await describe()).output,'int');
        assert.equal(await hover(file,'Append(rows'),'Give · T[] Append(T[] items, T value)');
        assert.match(await hover(file,'[^1]'),/one element of V\[\]/);
        assert.match(await hover(file,'^1]'),/V\[\] · .*last element/);
        assert.equal(await hover(file,'Extend<Rate>'),'Give · Rate[] Extend<Rate>(Rate[] rows, Rate item) · closed');
        assert.equal(await hover(file,'cents;\n'),'Give · int Rate.cents');

        const tools = await open('Tools.gv',library);
        const use = await open('Buyer.gv',client);
        const hidden = await open('Elsewhere.gv','namespace Other; public int Size(){return 1;}');
        assert((await bind(tools,use,hidden)).valid,JSON.stringify([...latest]));
        assert.equal(await hover(use,'Copy<int>'),'Give · int[] Copy<int>(int[] items) · closed');
        await target(tools,'D[] Copy',tools,'D>(D[]');
        await target(tools,'D[] items',tools,'D>(D[]');
        await target(tools,'E /*',tools,'E> {');
        await target(tools,'X[]()',tools,'X>()');
        await target(use,'Grow<int>',tools,'Grow<A>');
        await target(use,'data[0]',tools,'data;');
        assert.equal(await hover(tools,'data,item'),'Give · A[] Shelf<A>.data');
        assert.equal(await hover(tools,'Append(xs'),'Give · A[] Append(A[] items, A value)');
        assert.equal(await hover(tools,'ReplaceAt(xs'),'Give · C[] ReplaceAt(C[] items, int index, C value)');
        assert.equal(await hover(tools,'Count(rows'),'Give · int Count(B[] items)');
        assert.match(await hover(tools,'[n]'),/one element of B\[\]/);
        assert.equal(await hover(use,'data[0]'),'Give · int[] Shelf<int>.data');
        assert.equal(await hover(use,'Count(updated'),'Give · int Count(int[] items)');
        assert.equal((await hints(use,'data[0]')).data,'int[] · Shelf<int> field');
        assert.equal((await hints(hidden,'1;')).Shelf,undefined);
        const uses = await session.sendRequest('textDocument/references',{textDocument:tools.doc,
            position:at(tools,'E /*'),context:{includeDeclaration:true}});
        assert.deepEqual(uses.map(u=>u.range.start),[at(tools,'E> {'),at(tools,'E /*')]);
        await change(tools,library.replace('xs.data,item','xs.removed,item'));
        assert.equal(await hover(use,'data[0]'),undefined);
        assert.equal(await query('definition',use,'data[0]'),null);
        assert.equal((await hints(use,'data[0]')).data,undefined);
        assert(latest.get(tools.doc.uri).length);
        await change(tools,'// moved 🎸\r\n'+library);
        await change(tools,library,true);
        await target(use,'data[0]',tools,'data;');
        assert.equal(await hover(use,'data[0]'),'Give · int[] Shelf<int>.data');
        const {pin,plan,view} = sealedLibrary(library,client);
        const textDocuments = [use.doc];
        const {id,valid} = await send('givePackage',{textDocuments,library:{modules:[pin],recordEntries:[]}});
        assert(valid,JSON.stringify([...latest]));
        await target(use,'Grow<int>',view,'Grow<A>');
        await target(use,'data[0]',view,'data;');
        assert.equal(await hover(use,'data[0]'),'Give · int[] Shelf<int>.data');
        assert.deepEqual(Buffer.from((await send('givePackagePlan',{textDocuments,id})).bytes,'base64'),plan);
        await bind();
        await assert.rejects(send('givePackagePlan',{textDocuments,id}),e=>e.code===-32801);
        assert.equal(await query('definition',use,'Grow<int>'),null);
    } finally {
        updates.off('update',save);
        await bind();
    }
    console.log('PASS array operations, typed slots, projections, source and pinned imports, invalidation and repair');
};
