// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');

module.exports = async (session, updates) => {
    const doc = {uri:'file:///offline/capture/Parcels.gv',version:1};
    const source = 'namespace Parcels; record Rate{int basePrice;int extra;} record Order{Rate rate;}' +
        ' public int main(int n){var order=Order(Rate(7,4));var cost=()=>order.rate.extra;' +
        'var sum=0;for(var i=0;i<n;i++){if(i==0){sum=sum+order.rate.basePrice;}else{sum=sum+cost();}}return sum;}';
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Parcels.gv'});
    let latest;
    const collect = event => { if (event.uri===doc.uri) latest=event; };
    const diagnostics = () => {
        assert.equal(latest?.version,doc.version);
        return latest.diagnostics;
    };
    const change = async text => {
        ++doc.version;
        await session.sendNotification('textDocument/didChange',{textDocument:doc,contentChanges:[{text}]});
        await session.sendRequest('monadsharp/profile',{textDocument:doc});
        return diagnostics();
    };
    const at = (method,character) => session.sendRequest('textDocument/'+method,
        {textDocument:doc,position:{line:0,character}});
    const verify = async () => {
        assert.deepEqual(diagnostics(),[]);
        for (const token of ['extra','basePrice']) {
            const offset = source.lastIndexOf(token);
            const choices = await at('completion',offset);
            assert.deepEqual(choices.map(c=>c.label).sort(),['basePrice','extra']);
            const target = await at('definition',offset+1);
            assert.equal(target?.uri,doc.uri);
            assert.equal(target.range.start.character,source.indexOf(token));
        }
        const use = source.lastIndexOf('order.rate');
        assert.equal((await at('definition',use+1)).range.start.character,source.indexOf('order='));
    };
    updates.on('update',collect);
    try {
        await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,languageId:'monadsharp',text:source}});
        assert((await session.sendRequest('monadsharp/giveProject',{textDocument:doc,manifest})).valid);
        await verify();
        const bad = source.replace('.basePrice','.unknown');
        assert((await change(bad)).some(d=>d.code==='MS5100' && d.range.start.character===bad.indexOf('unknown')));
        assert.equal(await at('definition',bad.indexOf('unknown')+1),null);
        await change(source);
        await verify();
        console.log('PASS nested loop and lambda field completion, navigation, unknown field and repair');
    } finally {
        updates.off('update',collect);
        await session.sendNotification('textDocument/didClose',{textDocument:doc});
    }
};
