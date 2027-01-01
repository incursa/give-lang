// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const library = `namespace Wrappers;
public record Box<T>{ T item; }
public T Id<T>(T x){return x;}
public Box<T> Wrap<T>(T x){return Box<T>(x);}
public T[] Rows<T>(T x){return Append(T[](),x);}`;
const records = `private record Other { int cents; public operation int Read(){return 2;} }
private record Rate {
    int cents;
    private operation int Secret(){return 0;}
    public operation int Read(){return self.cents;}
}`;
const client = `namespace Buyer;
import Wrappers;
${records}
public int main(int n){
    var old = Other(n).Read();
    return Id<Rate>(Rate(n)).Read() + Wrap<Rate>(Rate(n)).item.cents
        + Rows<Rate>(Rate(n))[^1].Read() + old;
}`;

function pack(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-receivers-'));
    try {
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        fs.writeFileSync(path.join(cwd,'Lib.gv'),text);
        fs.writeFileSync(path.join(cwd,'Lib.gv.json'),JSON.stringify({schema:'give.project.v3',source:'Lib.gv'}));
        const raw=execFileSync('dotnet',[cli,'pack','Wrappers','Lib.gv'],{cwd});
        const sha256=createHash('sha256').update(raw).digest('hex');
        return {pin:{sha256,bytes:raw.toString('base64')},doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports = async function genericReceivers({session,open,change,query,send,at}) {
    const local=client.replace('import Wrappers;',library.replace('namespace Wrappers;','').replaceAll('public','private'));
    const file=await open('Buyer.gv',local,true);
    const hover=async key=>(await query('hover',file,key))?.contents.value;
    const choices=async key=>Object.fromEntries((await query('completion',file,key)).map(i=>[i.label,i.detail]));
    const refs=key=>session.sendRequest('textDocument/references',
        {textDocument:file.doc,position:at(file,key),context:{includeDeclaration:true}});
    async function target(key,owner,spelling) {
        const loc=await query('definition',file,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,spelling),key);
    }
    const members={cents:'int · Rate field',Read:'int Read()'};
    async function verified(owner) {
        await target('Read() + Wrap',file,'Read(){return self');
        await target('Read() + old',file,'Read(){return self');
        await target('item.cents',owner,'item;');
        await target('Rows<Rate>',owner,'Rows<T>');
        assert.equal(await hover('item.cents'),'Give · Rate Box<Rate>.item');
        assert.equal(await hover('Rows<Rate>'),'Give · Rate[] Rows<Rate>(Rate x) · closed');
        assert.deepEqual(await choices('Read() + old'),members);
        assert.deepEqual((await refs('Read() + old')).map(r=>r.range.start),
            ['Read(){return self','Read() + Wrap','Read() + old'].map(key=>at(file,key)));
        assert.deepEqual(await refs('Read(){return self'),await refs('Read() + old'));
        assert.equal((await refs('cents\n')).length,3);
    }
    const tail=(source,expr)=>source.slice(0,source.indexOf('return Id<Rate>'))+'return '+expr+';\n}';
    await verified(file);
    for (const expr of ['Id<Rate>(Rate(n)).','Rows<Rate>(Rate(n))[0].','Wrap<Rate>(Rate(n)).item.']) {
        await change(file,tail(local,expr));
        assert.deepEqual(await choices(';\n}'),members);
    }
    await change(file,tail(local,'Id<Rate>(Rate(n)).').slice(0,-3));
    const eof=await session.sendRequest('textDocument/completion',
        {textDocument:file.doc,position:at(file,'Rate(n)).',9)});
    assert.deepEqual(eof.map(x=>x.label).sort(),['Read','cents']);
    await change(file,tail(local,'Rows<Rate>(Rate(n))[0].').replace(
        'return Rows<Rate>(Rate(n))[0].;', 'int value=Rows<Rate>(Rate(n))[0].; return value;'));
    assert.deepEqual(await choices('; return value;'),members);
    await change(file,tail(local,'Id<Rate>(Rate(n)).Re'));
    const [edit]=await query('completion',file,';\n}');
    assert.equal(edit.textEdit.newText,'Read');
    assert.deepEqual(edit.textEdit.range.start,at(file,'Re;'));
    await change(file,tail(local,'Id<Rate>(Other(n)).'));
    assert.deepEqual(await choices(';\n}'),{});
    await change(file,tail(local,'Id<Rate>(Rate(n)).').replace('Other(n).Read()', 'Unknown(n)'));
    assert.deepEqual(await choices(';\n}'),{});

    // Both display names are Result<Box<int>>. Only one declaration owns a field.
    const recovery=`namespace Cases;
private record Box<T>{ T item; }
private record Result<T>{ T own; }
public int main(int n){
    var real=Result<Box<int>>(Box<int>(n));
    var test=Attempt(Box<int>(1/n));
    return real.own.item + test.value.item + Recover(Require(n,Box<int>(n)),Box<int>(0)).item;
}`;
    await change(file,recovery);
    await target('own.item',file,'own;');
    await target('item + Recover',file,'item;');
    assert.deepEqual(Object.keys(await choices('own.item')),['own']);
    assert.deepEqual(Object.keys(await choices('value.item')).sort(),['error','ok','value']);
    assert.match(await hover('value.item'),/Box<int> Result<Box<int>>\.value.*raises Contract/);
    assert.equal(await query('definition',file,'value.item'),null);
    assert.deepEqual(await refs('value.item'),[]);
    assert.equal(await hover('Attempt('),'Give · Result<Box<int>> Attempt(Box<int> value)');
    assert.equal(await hover('Recover('),'Give · Box<int> Recover(Box<int> attempt, Box<int> fallback)');
    await change(file,recovery.replace('1/n','missing'));
    assert.deepEqual(await choices('value.item'),{});

    const lib=await open('Lib.gv',library);
    const bind=(...modules)=>send('givePackage',{textDocuments:modules.length?[file.doc]:[lib.doc,file.doc],
        library:{modules,recordEntries:[]}});
    const plan=id=>send('givePackagePlan',{id,textDocuments:[file.doc]});
    try {
        await change(file,client);
        assert((await bind()).valid);
        await verified(lib);
        // Losing the import grammar can turn >(...) into a comparison.
        // Neither the argument's field nor its operation belongs to Box.
        for (const member of ['cents','Read()']) {
            await change(file,tail(client,'Wrap<Rate>(Rate(n)).'+member));
            const key=member+';\n}';
            assert.equal(await query('definition',file,key),null);
            assert.equal(await hover(key),undefined);
            assert.deepEqual(await choices(key),{});
        }
        await change(file,tail(client,'Wrap<Rate>(Rate(n)).'));
        assert.deepEqual(await choices(';\n}'),{item:'Rate · Box<Rate> field'});
        await change(lib,library.replace('return x;', 'return missing;'));
        assert.deepEqual(await choices(';\n}'),{});
        await change(lib,'// moved\n'+library);
        await change(file,client);
        await verified(lib);

        const first=pack(library), second=pack('// revised\n'+library.replace('T item;', 'T payload;'));
        const prior=await bind(first.pin);
        assert(prior.valid);
        await verified(first);
        const current=await bind(second.pin);
        assert(!current.valid);
        assert.equal(await query('definition',file,'item.cents'),null);
        await assert.rejects(plan(prior.id),e=>e.code===-32801);
        await change(file,tail(client,'Wrap<Rate>(Rate(n)).'));
        assert.deepEqual(await choices(';\n}'),{payload:'Rate · Box<Rate> field'});
        // An isolated completion must not publish a repaired program or a link.
        await assert.rejects(plan(current.id),e=>e.code===-32602);
        assert.equal(await query('definition',file,'Wrap<Rate>'),null);
        await change(file,'// shifted\n'+client.replace('item.cents','payload.cents'));
        await target('payload.cents',second,'payload;');
        assert.equal(await hover('payload.cents'),'Give · Rate Box<Rate>.payload');
        assert((await plan(current.id)).bytes);
        await assert.rejects(bind({...first.pin,sha256:second.pin.sha256}),e=>e.code===-32602);
        await target('payload.cents',second,'payload;');
    } finally { await send('givePackage',{textDocuments:[]}); }
};
