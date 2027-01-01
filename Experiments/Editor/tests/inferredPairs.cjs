// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

function seal(namespace, text) {
    const cwd = fs.mkdtempSync(path.join(os.tmpdir(),'give-inferred-pairs-'));
    try {
        const source = namespace+'.gv';
        fs.writeFileSync(path.join(cwd,source),text);
        fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        const cli = path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
        const raw = execFileSync('dotnet',[cli,'pack',namespace,source],{cwd});
        const sha256 = createHash('sha256').update(raw).digest('hex');
        return {pin:{sha256,bytes:raw.toString('base64')},text,doc:{uri:'give-module:/'+sha256+'/0.gv.txt'}};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports = async function inferredPairs({session,updates,open,change,query,send,at}) {
    const choice = 'namespace Choice; public K Pick<K,V>(V a,K b){return b;}';
    const swapped = '// moved 🎸\r\n'+choice.replace('V a,K b){return b;', 'K a,V b){return a;');
    const lib = await open('Choice.gv',choice);
    const use = await open('PairCaller.gv',
        'namespace Demo; import Choice; public int main(int n){var r=Pick(true,n);return n;}');
    const bind = owner => send('givePackage',{textDocuments:owner.pin?[use.doc]:[owner.doc,use.doc],
        library:{modules:owner.pin?[owner.pin]:[],recordEntries:[]}});
    const hover = async key => (await query('hover',use,key))?.contents.value;
    const refs = key => session.sendRequest('textDocument/references',{textDocument:use.doc,
        position:at(use,key),context:{includeDeclaration:true}});
    const location = (file,key,length) => ({uri:file.doc.uri,range:{start:at(file,key),end:at(file,key,length)}});
    async function check(owner,key,slot,index,signature) {
        const name = key.split(/[ (]/)[0];
        const call = location(use,key,name.length);
        const target = location(owner,name+'<K',name.length);
        const info = await query('hover',use,key);
        assert.equal(info?.contents.value,'Give · '+signature+' · inferred',key);
        assert.deepEqual(info.range,call.range);
        assert.deepEqual(await query('definition',use,key),target);
        assert.deepEqual(await refs(key),[target,call]);
        const help = await query('signatureHelp',use,slot);
        assert.equal(help?.activeParameter,index,slot);
        assert.equal(help.signatures[0].label,signature);
    }
    async function absent(key) {
        assert.equal(await query('hover',use,key),null);
        assert.equal(await query('definition',use,key),null);
        assert.deepEqual(await refs(key),[]);
    }
    let issues;
    const note = event => { if (event.uri===use.doc.uri) issues=event.diagnostics; };
    updates.on('update',note);
    try {
        // Same caller version and positions. Argument order follows the declaration.
        async function pick(owner,first,second) {
            await check(owner,'Pick(','n);',1,first+' Pick<'+first+','+second+'>(bool a, int b)');
            assert.equal(await hover('r='),first+' r');
        }
        assert((await bind(lib)).valid);
        await pick(lib,'int','bool');
        await change(lib,choice.replace('V a','K a'));
        await absent('Pick(');
        assert.equal(await query('signatureHelp',use,'n);'),null);
        await change(lib,swapped);
        await change(lib,choice,true);
        await pick(lib,'bool','int');
        for (const [text,a,b] of [[choice,'int','bool'],[swapped,'bool','int']]) {
            const pin = seal('Choice',text);
            assert((await bind(pin)).valid);
            await pick(pin,a,b);
        }

        const dictionary = fs.readFileSync(path.resolve(__dirname,'../../../examples/collections/Dictionary.gv'),'utf8');
        const buyer = `namespace Buyer;
import Collections;
private record Rate { int cents; }
public int main(int n){
    var rates=Add(Empty<text,Rate>(),"a",Rate(n));
    return GetOr /* 🎸 */ (Replace(rates,"a",Rate(9)),"a",Rate(0)).cents;
}`.replaceAll('\n','\r\n');
        const source = await open('InferredDictionary.gv',dictionary);
        await change(use,buyer);
        for (const owner of [source,seal('Collections',dictionary)]) {
            assert((await bind(owner)).valid);
            const map = 'Dictionary<text,Rate>';
            await check(owner,'Add(','Empty<',0,map+' Add<text,Rate>('+map+' d, text key, Rate item)');
            await check(owner,'Replace(','Rate(9)',2,map+' Replace<text,Rate>('+map+' d, text key, Rate item)');
            await check(owner,'GetOr /*','Rate(0)',2,'Rate GetOr<text,Rate>('+map+' d, text key, Rate fallback)');
            assert.deepEqual(await query('definition',use,'cents;\r'),location(use,'cents; }',5));
            assert.deepEqual(await refs('Rate {'),['Rate {','Rate>()','Rate(n)','Rate(9)','Rate(0)']
                .map(k=>location(use,k,4)));

            await change(use,buyer.replace('Rate(9)','n'));
            await absent('GetOr /*');
            assert(issues.some(d=>d.code==='GV2084'));
            await change(use,buyer.replace('Empty<text,Rate>()','Empty()'));
            await absent('Empty()');
            await change(use,buyer.replace(/return GetOr.*;/,'return rates.values[0].cents;'));
            await absent('values[');
            assert(issues.some(d=>d.code==='GV2090'));
            await change(use,buyer.replace(/return GetOr.*;/,'return Replace(rates,"a",Rate(n)).;'));
            assert.deepEqual(await query('completion',use,';\r\n}'),[]);
            await change(use,buyer);
            assert.equal(await hover('cents;\r'),'Give · int Rate.cents');
        }
        // A rejected bare call must not bind an open result K to a record
        // that merely shares the type variable's spelling.
        await send('givePackage',{textDocuments:[]});
        const collision = 'namespace Demo; private record K{int cents; } private K Pick<K,V>(V a,K b){return b;} '+
            'public int main(int n){var r=Pick(true,n);return r.cents;}';
        await change(use,collision);
        await absent('cents;}');
        assert.deepEqual(await query('completion',use,'cents;}'),[]);
        assert.notEqual(await hover('r='),'K r');
        assert(issues.some(d=>d.code==='GV2085'));
        await change(use,collision.replace('record K','record Price').replace('Pick(true,n)','Pick<Price,bool>(true,Price(n))'));
        assert.equal(await hover('r='),'Price r');
        assert.deepEqual(await query('definition',use,'cents;}'),location(use,'cents; }',5));
        assert.deepEqual(issues,[]);
        console.log('PASS exact inferred pairs, reordered formal slots, edited and pinned Dictionary, private fields and repair');
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
};
