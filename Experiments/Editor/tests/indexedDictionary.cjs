// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const base = path.resolve(__dirname,'../../../examples/collections');
const read = name => fs.readFileSync(path.join(base,name),'utf8');
function seal() {
    const cli = path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    const bytes = execFileSync('dotnet',[cli,'pack','Indexes','IndexedDictionary.gv'],{cwd:base});
    const sha256 = createHash('sha256').update(bytes).digest('hex');
    return {text:read('IndexedDictionary.gv'),doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},
        pin:{sha256,bytes:bytes.toString('base64')}};
}

module.exports = async function indexedDictionary({session,updates,open,change,query,send,at}) {
    const original = read('IndexedDictionary.gv');
    const source = read('inventory/movements/Inventory.gv');
    const lib = await open('IndexedDictionary.gv',original);
    const stock = await open('Inventory.gv',source);
    const restock = await open('Restock.gv',read('inventory/movements/Restock.gv'));
    const dirs = new Map();
    const onDiagnostics = d => dirs.set(d.uri, d.diagnostics);
    const bind = (files, ...modules) => send('givePackage',{textDocuments:files.map(f=>f.doc),
        library:{modules,recordEntries:[]}});
    const hover = async(f,key)=>(await query('hover',f,key))?.contents.value;
    async function target(f,key,owner,decl) {
        const loc=await query('definition',f,key);
        assert.equal(loc?.uri,owner.doc.uri,key);
        assert.deepEqual(loc.range.start,at(owner,decl),key);
    }
    async function view(owner) {
        await target(stock,'EmptyIndex<',owner,'EmptyIndex<K');
        await target(stock,'SetIndexed(stock',owner,'SetIndexed<K');
        await target(stock,'GetIndexedOr(stock',owner,'GetIndexedOr<K');
        await target(restock,'CountStock(changes)',stock,'CountStock(Movement');
        const labels = (await query('completion',stock,'stock, bin, 0')).map(i=>i.label);
        assert(labels.includes('GetIndexedOr'));
        assert(!labels.some(l=>['InsertMissing','Bucket','UpdateRow','TextCode','FindCode'].includes(l) || /^GiveLocal\d+/.test(l)));
        const h = await hover(stock,'GetIndexedOr(stock');
        assert.match(h,/int GetIndexedOr<BinId,int>\(IndexedDictionary<BinId,int> d, BinId key, int fallback\)/);
        const help = await query('signatureHelp',stock,'bin, 0');
        assert.equal(help.activeParameter,1);
        assert.match(help.signatures[0].label,/BinId key, int fallback/);
    }

    updates.on('update',onDiagnostics);
    try {
        const bound = await bind([lib,stock,restock]);
        assert(bound.valid,JSON.stringify([...dirs]));
        await view(lib);
        await target(lib,'Bucket(code, Count',lib,'Bucket(int code');
        await target(lib,'FindCode<K, V>(d,',lib,'FindCode<K, V>(Indexed');
        await target(lib,'TextCode(key)',lib,'TextCode(string');
        const refs = await session.sendRequest('textDocument/references',{textDocument:lib.doc,
            position:at(lib,'Bucket(int code'),context:{includeDeclaration:true}});
        assert.equal(refs.length,4);
        assert(refs.every(r=>r.uri===lib.doc.uri));
        await change(lib,original.replace('private int FindCode','public int FindCode'));
        assert((await query('completion',stock,'stock, bin, 0')).some(i=>i.label==='FindCode'));
        await change(lib,'// shifted\r\n'+original);
        await view(lib);
        await change(stock,source.replace('ordinal(number);',''));
        assert.equal(await query('definition',stock,'GetIndexedOr(stock'),null);
        assert.match(JSON.stringify(dirs.get(stock.doc.uri)),/GV2091/);
        await change(stock,source);
        await view(lib);
        const pinned=seal();
        assert((await bind([stock,restock],pinned.pin)).valid,JSON.stringify([...dirs]));
        await view(pinned);
        await change(stock,source.replace('return result;', 'var i = FindCode<BinId,int>(stock, BinId(1), 7); return result;'));
        assert.equal(await query('definition',stock,'FindCode<BinId'),null);
        assert(dirs.get(stock.doc.uri).length>0);
        await change(stock,source);
        await view(pinned);
        const wordSource = read('words/Words.gv');
        const words = await open('Words.gv',wordSource);
        const tally = await open('Tally.gv',read('words/Tally.gv'));
        async function textKeys(owner) {
            await target(words,'GetNameOr(table',owner,'GetNameOr<V>');
            await target(words,'SetName(table',owner,'SetName<V>');
            await target(tally,'CountWords(words)',words,'CountWords(Word');
            const value = await hover(words,'GetNameOr(table');
            assert.match(value,/int GetNameOr<int>\(IndexedDictionary<(string|text),int> d, (string|text) key, int fallback\)/);
            const list = (await query('completion',words,'table, word.text, 0')).map(i=>i.label);
            assert(list.includes('SetName'));
            assert(!list.some(l=>['Bucket','FindCode','TextCode'].includes(l) || /^GiveLocal\d+/.test(l)));
        }
        assert((await bind([lib,words,tally])).valid,JSON.stringify([...dirs]));
        await textKeys(lib);
        assert((await bind([words,tally],pinned.pin)).valid,JSON.stringify([...dirs]));
        await textKeys(pinned);
        await change(words,wordSource.replace('word.text, 0','word.text, false'));
        assert.equal(await query('definition',words,'GetNameOr(table'),null);
        assert.match(JSON.stringify(dirs.get(words.doc.uri)),/GV2084/);
        await change(words,wordSource);
        await textKeys(pinned);
        const weightSource = read('ids/Weights.gv');
        const weights = await open('Weights.gv',weightSource);
        async function wideKeys(owner) {
            await target(weights,'GetWordOr(corrected',owner,'GetWordOr<V>');
            await target(weights,'ReplaceWord(weights',owner,'ReplaceWord<V>');
            assert.match(await hover(weights,'GetWordOr(corrected'),
                /Reading GetWordOr<Reading>\(IndexedDictionary<ulong,Reading> d, ulong key, Reading fallback\)/);
            const help = await query('signatureHelp',weights,'label, Reading(-1)');
            assert.equal(help.activeParameter,1);
            assert.match(help.signatures[0].label,/ulong key, Reading fallback/);
            const labels = (await query('completion',weights,'corrected, label')).map(i=>i.label);
            assert(labels.includes('WordFind'));
            assert(!labels.some(l=>['WordCode','FindCode','Bucket'].includes(l)||/^GiveLocal\d+/.test(l)));
        }
        assert((await bind([lib,weights])).valid,JSON.stringify([...dirs]));
        await wideKeys(lib);
        assert((await bind([weights],pinned.pin)).valid,JSON.stringify([...dirs]));
        await wideKeys(pinned);
        await change(weights,weightSource.replace('corrected, label','corrected, false'));
        assert.equal(await query('definition',weights,'GetWordOr(corrected'),null);
        assert.match(JSON.stringify(dirs.get(weights.doc.uri)),/GV2084|MS3058/);
        await change(weights,weightSource);
        await wideKeys(pinned);
        console.log('PASS indexed inventory, text and ulong keys, private helpers, module lookup, edit and repair');
    } finally {
        updates.off('update',onDiagnostics);
        await send('givePackage',{textDocuments:[]});
    }
};
