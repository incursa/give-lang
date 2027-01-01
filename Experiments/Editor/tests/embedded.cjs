// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');

module.exports = async (session, updates) => {
    const doc = name => ({uri:'file:///offline/embedded/'+name+'.gv', version:1});
    const value = doc('Cards'), api = doc('Api'), client = doc('Order');
    const posted = new Map();
    const on = entry => posted.set(entry.uri,entry);
    updates.on('update', on);
    const diagnostics = target => {
        const event = posted.get(target.uri);
        assert.equal(event?.version,target.version);
        return event.diagnostics;
    };
    const open = (target,text) => session.sendNotification('textDocument/didOpen',
        {textDocument:{...target,languageId:'monadsharp',text}});
    const profile = (textDocument, extra = {}) => session.sendRequest('monadsharp/profile',{textDocument,...extra});
    const edit = async (textDocument,text) => {
        ++textDocument.version;
        await session.sendNotification('textDocument/didChange',{textDocument,contentChanges:[{text}]});
        await profile(textDocument);
    };
    const option = async enabled => {
        await session.sendNotification('workspace/didChangeConfiguration',
            {settings:{monadsharp:{embeddedLanguages:{enabled}}}});
        await profile(value);
    };
    const fixes = (range,only=['quickfix']) => session.sendRequest('textDocument/codeAction',
        {textDocument:{uri:value.uri},range,context:{only,diagnostics:diagnostics(value)}});
    const source = 'namespace Cards;\r\n// give.syntax details json\r\nstring Card(string details){return details;}\r\n' +
        'public string main(int n){return Card(" [ \\"🎟️\\" , 1\\u002c ]");}';
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Cards.gv'});
    try {
        await open(value,source);
        const attached = await session.sendRequest('monadsharp/giveProject',{textDocument:value,manifest});
        assert(attached.valid);
        const [warning] = diagnostics(value);
        assert.equal(warning.code,'JSON003');
        assert.equal(warning.severity,2);
        const col=source.split('\r\n')[3].indexOf('\\u002c');
        assert.deepEqual(warning.range,{start:{line:3,character:col},end:{line:3,character:col+6}});
        assert.equal(await profile(value,{expectedManifest:manifest}),'give');
        const [fix] = await fixes(warning.range);
        assert.deepEqual(fix.edit.documentChanges,[{textDocument:value,edits:[{range:warning.range,newText:''}]}]);
        assert.deepEqual(await fixes(warning.range,['refactor']),[]);
        const origin = {line:0,character:0};
        assert.deepEqual(await fixes({start:origin,end:origin}),[]);
        await option(false);
        assert.deepEqual(diagnostics(value),[]);
        assert.deepEqual(await fixes(warning.range),[]);
        await option(true);
        assert.deepEqual(diagnostics(value),[warning]);
        await edit(value,source.replace('\\u002c',''));
        assert.deepEqual(diagnostics(value),[]);
        assert.notEqual(fix.edit.documentChanges[0].textDocument.version,value.version);
        assert.deepEqual(await fixes(warning.range),[]);
        await edit(value,source.replace('Card(" [ \\"🎟️\\" , 1\\u002c ]")','Card(true)'));
        assert(diagnostics(value).some(d => d.severity===1 && d.code==='MS5108'));
        await assert.rejects(profile(value,{expectedManifest:manifest}),e=>e.code===-32803);
        await edit(value,source.replace('\\u002c',''));
        const spec = 'namespace Core;\n// give.syntax data json\npublic string Send(string name,string data){return data;}';
        const order = 'namespace Cart; import Core; public string Label(int n){return Send("?",$$"""{"n":{{n}},"🚲":!}""");}';
        await open(api,spec);
        await open(client,order);
        assert((await session.sendRequest('monadsharp/givePackage',{textDocuments:[api,client]})).valid);
        const starts = () => diagnostics(client).map(d => d.range.start.character);
        assert.deepEqual(starts(),[order.indexOf('!')]);
        await edit(api,spec.replace('data json','name json'));
        assert.deepEqual(starts(),[order.indexOf('?')]);
        await edit(api,spec.replace('data json','data other'));
        assert.deepEqual(starts(),[]);
        await edit(api,spec);
        assert.deepEqual(starts(),[order.indexOf('!')]);
        await edit(api,spec.replace('return data','return false'));
        assert(diagnostics(api).length > 0);
        assert.deepEqual(starts(),[]);
        await edit(api,spec);
        assert.deepEqual(starts(),[order.indexOf('!')]);
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        console.log('PASS advisory JSON, escaped quick fix, Run eligibility, opt out and cross-file metadata edits');
    } finally {
        updates.off('update', on);
        for (const textDocument of [api,client,value])
            await session.sendNotification('textDocument/didClose',{textDocument});
    }
};
