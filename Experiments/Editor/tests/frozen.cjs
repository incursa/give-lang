// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

// This URI is never materialized. Drive the real server using unsaved text.
module.exports = async function frozen(session, updates) {
    const doc = {uri:'file:///offline/frozen/Codes.gv', version:1, selection:'auto'};
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Codes.gv'});
    const input = [
        'namespace Tables;',
        'private const FrozenBytes Zebra = FreezePages(1, Page);',
        'private const FrozenBytes Codes = FreezePages(2 + 2, Page);',
        'private bytes Page(int index) { return Byte(index); }',
        'public int main(int n) { return Codes[n] + Zebra[0]; }'
    ].join('\r\n');
    let source = input, latest;
    function receive(message) { if (message.uri===doc.uri) latest=message; }
    function issues() {
        assert.equal(latest.version,doc.version);
        return latest.diagnostics;
    }
    function at(needle) {
        const offset=source.indexOf(needle);
        assert.notEqual(offset,-1,needle);
        const lines=source.slice(0,offset).split('\n');
        return {line:lines.length-1,character:lines.at(-1).length};
    }
    const send=(method,args={})=>session.sendRequest('monadsharp/'+method,{textDocument:doc,...args});
    const query=(method,token)=>session.sendRequest('textDocument/'+method,{textDocument:doc,position:at(token)});
    const hover=async token=>(await query('hover',token))?.contents.value;
    const check=(expectedManifest=null)=>send('checkFrozen',{expectedManifest});
    async function change(text) {
        source=text;
        doc.version++;
        await session.sendNotification('textDocument/didChange',{textDocument:doc,contentChanges:[{text}]});
    }
    async function pending() {
        assert.equal(await send('profile'),'give-frozen');
        assert.equal(issues()[0]?.code,'GVFROZENCHECK');
        assert.equal(issues()[0].severity,3);
        assert.equal(await hover('Codes ='),'Give · const FrozenBytes Codes');
    }
    async function verified(length, expectedManifest=null) {
        assert.deepEqual(await check(expectedManifest),{uri:doc.uri,version:doc.version,valid:true,tables:2},JSON.stringify(issues()));
        assert.deepEqual(issues(),[]);
        const detail=length+' frozen bytes';
        for (const token of ['Codes =','Codes[n]'])
            assert.equal(await hover(token),'Give · '+detail+' · const FrozenBytes Codes');
        assert.equal(await hover('Zebra[0]'),'Give · 1 frozen byte · const FrozenBytes Zebra');
        assert.equal((await query('completion','Codes[n]')).find(c=>c.label==='Codes')?.documentation,detail);
        assert.deepEqual((await query('definition','Codes[n]')).range.start,at('Codes ='));
        assert.deepEqual((await query('definition','Page);')).range.start,at('Page(int'));
    }

    updates.on('update', receive);
    try {
        await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,text:source,languageId:'monadsharp'}});
        await pending();
        assert.deepEqual((await query('completion','Page);')).map(c=>c.label),['Page']);
        assert.equal((await query('signatureHelp','Page);')).activeParameter,1);
        await verified(4);
        await assert.rejects(send('run'),e=>e.code===-32803 && /give freeze/.test(e.message));
        await assert.rejects(check(manifest),e=>e.code===-32801);

        const prior={...doc};
        await change(input.replace('2 + 2','5'));
        await pending();
        await assert.rejects(send('checkFrozen',{textDocument:prior,expectedManifest:null}),e=>e.code===-32801);
        await verified(5);
        await change(input.replace('2 + 2','0'));
        await verified(0);
        await change(input.replace('FreezePages(2 + 2, Page)', '((FreezePages((2 + 2), ((Page)))))'));
        await verified(4);
        assert.deepEqual((await query('definition','Page))')).range.start,at('Page(int'));
        assert.deepEqual((await query('completion','Page))')).map(c=>c.label),['Page']);
        assert.equal((await query('signatureHelp','Page))')).activeParameter,1);
        const largeName='Codes'+'X'.repeat(512);
        await change(input.replace('namespace Tables;', 'namespace Tables; private const int PageLimit=3;')
            .replace('2 + 2','PageLimit').replaceAll('Codes',largeName));
        assert((await check()).valid,JSON.stringify(issues()));
        const summary=await hover(largeName+'[n]');
        assert(summary.length<256 && summary.includes('3 frozen bytes'));
        assert.equal(await hover('PageLimit=3'),'Give · 3 · const int PageLimit');
        for (const [invalid, code, token] of [
            [input.replace('Byte(index)','Byte(index + 255)'), 'GV2015', 'FreezePages(2'],
            [input.replace('2 + 2','1 / 0'), 'GV2015', '1 / 0'],
            [input.replace('2 + 2','-1'), 'GV2015', 'FreezePages(-1'],
            [input.replace('namespace Tables;', 'namespace Tables; import Give.Console;'), 'GV2081', 'namespace'],
            [input.replace('Byte(index)', 'Byte(Codes[index])'), 'GV2081', 'Codes ='],
            [input.replace('private const','public const'), 'GV2081', 'const FrozenBytes Zebra'],
            [input.replace('Codes[n]','Missing[n]'), 'MS5105', 'Missing']
        ]) {
            await change(invalid);
            await pending();
            const result=await check();
            assert(!result.valid && result.tables===0);
            const [issue]=issues();
            assert.equal(issue?.code,code,JSON.stringify(issues()));
            assert.equal(issue.severity,1);
            assert.deepEqual(issue.range.start,at(token));
            if (token==='1 / 0') assert.match(issue.message,/'Codes'/);
            assert.equal(await hover('Zebra[0]'),'Give · const FrozenBytes Zebra');
        }
        await change('// repaired 💡\r\n'+input);
        await verified(4);
        await send('giveProject',{manifest:'{}'});
        assert(!(await check('{}')).valid);
        assert.equal(issues()[0].code,'GVEDITOR');
        await send('giveProject',{manifest});
        await pending();
        await verified(4,manifest);
        await assert.rejects(send('profile',{expectedManifest:manifest,describeEntry:true}),
            e=>e.code===-32803 && /give freeze/.test(e.message));

        await change('namespace Tables; public int main(int n){ return n; }');
        assert.equal((await send('profile',{expectedManifest:manifest,describeEntry:true})).inputs,1);
        await assert.rejects(check(manifest),e=>e.code===-32803);
        await send('giveProject',{manifest:null});
        await change(input);
        const pkg=await send('givePackage',{textDocuments:[doc],library:{modules:[],recordEntries:[]}});
        assert(!pkg.valid);
        assert(issues().some(d=>d.severity===1));
        await assert.rejects(check(),e=>e.code===-32803);
        await send('givePackage',{textDocuments:[]});
        await pending();
        // A source-defined type with the same spelling stays ordinary,
        // including when the type is supplied by an explicitly bound package.
        const lib={uri:'file:///offline/frozen/Library.gv',version:1};
        await session.sendNotification('textDocument/didOpen',{textDocument:{...lib,languageId:'monadsharp',
            text:'namespace Ordinary; public record FrozenBytes { int value; }'}});
        await change('namespace Ordinary; private const FrozenBytes Codes=FrozenBytes(7); ' +
            'public int main(){return Codes.value;}');
        assert((await send('givePackage',{textDocuments:[lib,doc]})).valid,JSON.stringify(issues()));
        await send('givePackage',{textDocuments:[]});
        await session.sendNotification('textDocument/didClose',{textDocument:lib});
        await change('namespace Shadow; private record FrozenBytes { int value; } ' +
            'private const FrozenBytes Codes=FrozenBytes(7); public int main(){return Codes.value;}');
        assert((await send('giveProject',{manifest})).valid,JSON.stringify(issues()));
        assert.equal(await send('profile'),'give');
        await assert.rejects(check(manifest),e=>e.code===-32803);
        await send('giveProject',{manifest:null});
        const sample=fs.readFileSync(path.join(__dirname,'../../../examples/tables/Lookup.gv'),'utf8');
        await change(sample.replace('FreezePages(64,','FreezePages(2,'));
        assert.equal((await check()).tables,1);
        assert.equal(await hover('Codes[offset]'),'Give · 131072 frozen bytes · const FrozenBytes Codes');
        console.log('PASS explicit frozen check, table order, definitions, stale edits, faults, manifest, Run and package separation');
    } finally {
        updates.off('update',receive);
        // Consume the close notification before another suite opens a document.
        await session.sendNotification('textDocument/didClose',{textDocument:doc});
        await assert.rejects(send('profile'),e=>e.code===-32602);
    }
    await require('./frozenCollections.cjs')(session,updates);
};
