// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {execFileSync}=require('node:child_process');
const {createHash}=require('node:crypto');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const store=`namespace Vault;
public record Packet<V>{private int secret;private int[] keys;V payload;}
public Packet<V> Make<V>(int k,V v){return Packet<V>(k,Append(int[](),k),v);}
public int Read<V>(Packet<V> data){return data.keys[0];}`;
const use=`namespace Consumer;
import Vault;
private record Token{int secret; int keys;}
public int Get(int n){
    Packet<Token> box=Make<Token>(n,Token(n,3));
    return box.payload.keys+Read<Token>(box);
}`;
const other=`namespace Other;
import Vault;
private char Echo(char value){return value;}
public char Choose(int n){
    var box=Make<char>(n,'a');
    return box.payload;
}`;
const exposed='// shifted 🎸\r\n'+store.replace('private int[]','int[]');
const access=use.replace('Read<Token>(box)','box.keys[0]');

function seal(text) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-private-unary-'));
    try {
        const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const source='Packet.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const bytes=execFileSync('dotnet',[cli,'pack','Vault',source],{cwd});
        assert.equal(JSON.parse(bytes).schema,'give.module.v29');
        const sha256=createHash('sha256').update(bytes).digest('hex');
        return {text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},pin:{sha256,bytes:bytes.toString('base64')}};
    } finally {fs.rmSync(cwd,{recursive:true,force:true});}
}

module.exports=async function privateUnary({session,updates,open,change,query,send,at}) {
    const library=await open('Vault.gv',store);
    const local=await open('LocalPayload.gv',use);
    const scalar=await open('ScalarPayload.gv',other);
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),library:{modules,recordEntries:[]}});
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const hints=async(f,key,delta=0)=>Object.fromEntries((await session.sendRequest('textDocument/completion',
        {textDocument:f.doc,position:at(f,key,delta)})).map(c=>[c.label,c.detail]));
    const refs=async(f,key)=>(await session.sendRequest('textDocument/references',{
        textDocument:f.doc,position:at(f,key),context:{includeDeclaration:true}})).map(r=>[r.uri,r.range.start]);
    async function target(f,key,owner,decl) {
        const d=await query('definition',f,key);
        assert.deepEqual([d?.uri,d?.range.start],[owner.doc.uri,at(owner,decl)],key);
    }
    async function checked(owner) {
        await target(local,'Packet<Token>',owner,'Packet<V>{');
        await target(local,'payload.keys',owner,'payload;');
        await target(scalar,'payload;',owner,'payload;');
        await target(local,'keys+',local,'keys;');
        assert.deepEqual(await refs(local,'keys+'),[[local.doc.uri,at(local,'keys;')],[local.doc.uri,at(local,'keys+')]]);
        assert.deepEqual(await hints(local,'payload.keys'),{payload:'Token · Packet<Token> field'});
        assert.equal(await hover(scalar,'payload;'),'Give · char Packet<char>.payload');
        assert(!Object.hasOwn(await hints(local,'Make<Token>'),'Packet'));
    }
    async function incomplete() {
        // A single checked probe must preserve char contexts, even if the
        // library also has an int field with the same name as a local field.
        for (const [replacement,key,delta] of [
            ['return box.;',';\n}',0],['return box.pa;','pa;',2],
            ["return Echo(Make<char>(n,'a').);",');\n}',0],
            ["return Make<char>(n,'a').;",';\n}',0],['char ch=box.;return ch;',';return ch;',0]
        ]) {
            await change(scalar,other.replace('return box.payload;',replacement));
            assert.deepEqual(await hints(scalar,key,delta),{payload:'char · Packet<char> field'},replacement);
            assert.equal(await query('definition',scalar,'Make<char>'),null);
        }
        await change(scalar,other.replace('return box.payload;','return box.;').replace("n,'a'","missing,'a'"));
        assert.deepEqual(await hints(scalar,';\n}'),{});
        await change(scalar,other);
    }
    let issues=[];
    const note=e=>{if(e.uri===local.doc.uri) issues=e.diagnostics;};
    async function denied() {
        assert.equal(await query('definition',local,'keys[0]'),null);
        assert.equal(await hover(local,'keys[0]'),undefined);
        assert.deepEqual(await refs(local,'keys[0]'),[]);
        assert(!Object.hasOwn(await hints(local,'keys[0]'),'keys'));
        assert(issues.some(d=>d.code==='GV2090'));
    }
    async function constructorDenied() {
        await change(local,use.replace('Make<Token>(n,Token(n,3))','Packet<Token>(n,int[](),Token(n,3))'));
        assert.equal(await query('signatureHelp',local,'n,int[]()'),null);
        assert.equal(await query('definition',local,'Packet<Token>(n'),null);
        assert.equal(await hover(local,'Packet<Token>(n'),undefined);
        assert(issues.some(d=>d.code==='GV2090'));
        await change(local,use);
    }
    async function visible(owner) {
        await target(local,'keys[0]',owner,'keys;');
        assert.equal(await hover(local,'keys[0]'),'Give · int[] Packet<Token>.keys');
        assert.deepEqual(await hints(local,'keys[0]'),{keys:'int[] · Packet<Token> field',payload:'Token · Packet<Token> field'});
        // secret still forbids construction despite the now public keys.
        assert(!Object.hasOwn(await hints(local,'Make<Token>'),'Packet'));
    }
    updates.on('update',note);
    try {
        assert((await bind([library,local,scalar])).valid);
        await checked(library);
        await target(library,'keys[0]',library,'keys;');
        assert.deepEqual(Object.keys(await hints(library,'keys[0]')),['secret','keys','payload']);
        assert.equal((await query('signatureHelp',library,'k,Append')).signatures[0].label,
            'Packet<V>(int secret, int[] keys, V payload)');
        await incomplete();
        await constructorDenied();
        await change(local,access);
        await denied();
        await change(library,exposed);
        await visible(library);
        await change(library,store);
        await denied();
        await change(local,use);
        await checked(library);

        const hidden=seal(store), opened=seal(exposed);
        const clients=[local,scalar];
        assert((await bind(clients,opened.pin)).valid);
        await change(local,access);
        await visible(opened);
        assert(!(await bind(clients,hidden.pin)).valid);
        await denied();
        await change(local,use);
        await checked(hidden);
        await incomplete();
        await constructorDenied();
        await checked(hidden);
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS unary representation visibility, local shadowing, char completions, edits and pinned rebinds');
};
