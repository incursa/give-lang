// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async (session, updates) => {
    const doc = {uri:'file:///offline/context/Count.gv', version:1};
    const text = 'namespace Ids; public int main(string text){var bytes=Utf8(text);return ByteCount(bytes);}';
    let latest;
    const collect = event => { if (event.uri === doc.uri) latest = event; };
    const at = (method, character) => session.sendRequest('textDocument/'+method,
        {textDocument:doc, position:{line:0,character}});
    async function replace(source) {
        ++doc.version;
        await session.sendNotification('textDocument/didChange',{textDocument:doc, contentChanges:[{text:source}]});
        await session.sendRequest('monadsharp/profile',{textDocument:doc});
        assert.equal(latest.version, doc.version);
        return latest.diagnostics;
    }
    updates.on('update', collect);
    try {
        await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,languageId:'monadsharp',text}});
        const manifest = JSON.stringify({schema:'give.project.v3',source:'Count.gv'});
        assert((await session.sendRequest('monadsharp/giveProject',{textDocument:doc,manifest})).valid);
        for (const word of ['text','bytes']) {
            const use = text.lastIndexOf(word);
            assert.equal((await at('definition',use+1))?.range.start.character,text.indexOf(word));
            assert((await at('completion',use)).some(item=>item.label===word));
        }
        assert((await replace(text.replace('var bytes','var text'))).some(d=>d.code==='MS5104'));
        assert.deepEqual(await replace(text),[]);
        console.log('PASS contextual text and bytes, completion, navigation, duplicate and repair');
    } finally {
        updates.off('update',collect);
        await session.sendNotification('textDocument/didClose',{textDocument:doc});
    }
};
