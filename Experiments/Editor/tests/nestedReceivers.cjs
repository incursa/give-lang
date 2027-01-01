// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const library = `namespace Shapes;
public record Box<T>{ T item; }
public record Envelope<K,V>{ K code; private V secret; }
public K Fetch<K,V>(K x,V y){return x;}
public T Id<T>(T x){return x;}
public T[] Rows<T>(T x){return Append(T[](),x);}
public Envelope<K,V> Store<K,V>(K k,V v){return Envelope<K,V>(k,v);}`;
const header = `namespace Buyer;
import Shapes;
private record byte { int digits; }
private record Other { int item; public operation int Secret(){return 0;} }
private record Rate {
    int cents;
    private operation int Secret(){return 0;}
    public operation int Read(){return self.cents;}
}
private int Mix(int a,int b){return a+b;}
private int Measure(string s,int n){return n;}
private int Flag(bool b){return if(b){1}else{0};}
public int main(int n){
    var row=Box<int>(n); var rate=Rate(n);
    var packet=Store<int,int>(n,n);
    `;
const ready='return Mix(Id<Box<int>>(row).item, n);';
const program=body=>header+body+'\n}';

function pack(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-nested-'));
    try {
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const source='Shapes.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const bytes=execFileSync('dotnet',[cli,'pack','Shapes',source],{cwd});
        return {sha256:createHash('sha256').update(bytes).digest('hex'),bytes:bytes.toString('base64')};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports=async function nestedReceivers({session,updates,open,change,query,send,at}) {
    const lib=await open('ShapeLibrary.gv',library);
    const file=await open('NestedBuyer.gv',program(ready));
    const bind=(...modules)=>send('givePackage',{textDocuments:modules.length?[file.doc]:[lib.doc,file.doc],
        library:{modules,recordEntries:[]}});
    const plan=id=>send('givePackagePlan',{id,textDocuments:[file.doc]});
    const request=position=>session.sendRequest('textDocument/completion',{textDocument:file.doc,position});
    const labels=items=>items.map(s=>s.label).sort();
    const first='return Mix(Id<Box<int>>(row).|, n);';
    function unmark(marked) {
        const cursor=marked.indexOf('|');
        assert(cursor>=0 && cursor===marked.lastIndexOf('|'),marked);
        return {cursor,body:marked.slice(0,cursor)+marked.slice(cursor+1)};
    }
    async function check(marked,expected) {
        const {cursor,body}=unmark(marked);
        await change(file,program(body));
        const items=await request(at(file,body,cursor));
        assert.deepEqual(labels(items),expected,marked.slice(-160));
        return items;
    }

    const events=[];
    const observe=e=>events.push(e);
    updates.on('update',observe);
    try {
        const local=body=>program(body).replace('import Shapes;',
            library.replace('namespace Shapes;','').replaceAll('public','private'));
        await change(file,local(ready));
        await change(file,local(unmark(first).body));
        assert.deepEqual(labels(await request(at(file,', n);'))),['item']);
        await change(file,program(ready));
        assert((await bind()).valid);
        await check(first,['item']);
        const [field]=await check('return Mix(n,\r\n /* 🎸 (,) */ Id<Box<int>>(row).it|);',['item']);
        assert.deepEqual(field.textEdit.range,{start:at(file,'it);'),end:at(file,'it);',2)});
        assert.equal(field.textEdit.newText,'item');
        assert.equal(field.detail,'int · Box<int> field');
        await check('return Mix(n,Mix(Id<Rate>(rate).Re|, n));',['Read']);
        await check('var v=Mix(n,Rows<Rate>(rate)[^1].|); return v;',['Read','cents']);
        await check('int v=Mix(Id<Box<int>>(row).|,n); return v;',['item']);
        await check('return Mix(Id<Envelope<int,int>>(packet).|,n);',['code']);
        // In the unbound parse the inner ')' may appear to close Mix. Its
        // result type says nothing about the receiver in this argument.
        const pair='return Mix(Store<int,int>(n,n).|, n);';
        await check(pair,['code']);
        await check('return Mix(n,Store<int,int>(Mix(n,n),Mix(n,n)).|);',['code']);
        await check('return Mix(Fetch<byte,int>(byte(n),n).|,n);',['digits']);
        await check('return Mix(n,Store<int, /* (,) */ Rate>(n,rate).co|);',['code']);
        await check('return Mix(Store<int,int>(n,n).se|,n);',[]);
        await check('return Mix(Store<int,int>(n,n).Wi|,n);',[]);
        await check('return Mix(Store<int,int>(n,rate).|,n);',[]);
        await check('return Mix(Fetch<Rate,int>(rate,n).|,n);',['Read','cents']);
        for(const value of ['n','(n)','Mix(n,n)','n.WithBit(0,1)','Id<int>(n)','Fetch<int,Rate>(n,rate)']) {
            const [bit]=await check('return Mix('+value+'.|,n);',['WithBit']);
            assert.equal(bit.detail,'int WithBit(integer index, bit value)');
        }
        await change(file,program('return Mix(Store<int,int>(n,n).WithBit(0,1),n);'));
        assert.equal(await query('hover',file,'WithBit'),null);
        await check('return Measure($"v {Mix(Id<Box<int>>(row).|,n)}",n);',['item']);
        await check('return Measure($"v {Mix(1,n)}",Id<Box<int>>(row).|);',['item']);
        await check('return Flag(Id<Box<bool>>(Box<bool>(true)).|);',['item']);
        await check('return Measure(Id<Box<string>>(Box<string>("s")).|,n);',['item']);
        for(const body of [
            'return Mix(Id<Rate>(rate).Se|,n);',
            'return Mix(Id<Rate>(Other(n)).|,n);',
            'return Mix(Id<Box<int>>(row).|,missing);',
            'return Mix(,Id<Box<int>>(row).|);',
            'return Mix(Id<Box<int>>(row).|,rate.);',
            'return Unknown(Id<Box<int>>(row).|);',
            'var giveCompletionReceiver=n; return Mix(Id<Box<int>>(row).|,n);',
            '/*'+'x'.repeat(65536)+'*/ '+first
        ]) await check(body,[]);

        await check(first,['item']);
        const here=at(file,', n);');
        await change(lib,library.replace('return x;','return missing;'));
        assert.deepEqual(await request(here),[]);
        await change(lib,'// shifted\n'+library);
        assert.deepEqual(labels(await request(here)),['item']);
        await change(file,program(ready));
        const link=await query('definition',file,'item, n');
        assert.equal(link.uri,lib.doc.uri);
        assert.deepEqual(link.range.start,at(lib,'item;'));

        const one=await bind(pack(library));
        assert(one.valid);
        await check(pair,['code']);
        await check(first,['item']);
        const two=await bind(pack(library.replace('T item;', 'T payload;')));
        assert(!two.valid);
        const count=events.length;
        assert.deepEqual(labels(await request(here)),['payload']);
        await assert.rejects(plan(one.id),e=>e.code===-32801);
        await assert.rejects(plan(two.id),e=>e.code===-32602);
        assert.equal(await query('definition',file,'Id<Box<int>>'),null);
        assert.equal(events.length,count);
        await change(file,program(ready.replace('.item','.payload')));
        assert((await plan(two.id)).bytes);
    } finally {
        updates.off('update',observe);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS nested receiver completion, private fields, holes, stale sources and pins');
};
