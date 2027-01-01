// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');

// The price type is imported from a second namespace. Include another
// file in the consumer so source-local and unit offsets cannot coincide.
module.exports = async session => {
    const text = [
        'namespace Cart; private int One(){return 1;}',
        'namespace Cart; import Price; public int Total(int n){var cost=(int x)=>Cents(x);return (cost(n)+Cents(One())).units;}',
        'namespace Price; public record Cents{int units;public static Cents operator +(Cents a,Cents b){return Cents(a.units+b.units);}}'
    ];
    const docs = ['A','B','Money'].map(name => ({uri:'file:///offline/operators/'+name+'.gv',version:1}));
    const bind = async valid => {
        const result = await session.sendRequest('monadsharp/givePackage',{textDocuments:docs});
        assert.equal(result.valid,valid);
    };
    const change = async (index,value) => {
        text[index] = value;
        ++docs[index].version;
        await session.sendNotification('textDocument/didChange',{textDocument:docs[index],contentChanges:[{text:value}]});
    };
    const at = (method,token) => {
        const character = text[1].indexOf(token);
        assert(character >= 0);
        return session.sendRequest('textDocument/'+method, {textDocument:docs[1],position:{line:0,character}});
    };
    const resolved = async () => {
        const result = await at('definition','+Cents');
        assert.equal(result?.uri,docs[2].uri);
        assert.deepEqual(result.range.start,{line:0,character:text[2].indexOf('+')});
        assert.equal(result.range.end.character,result.range.start.character+1);
        assert.match((await at('hover','+Cents')).contents.value,/Cents\.operator \+\(Cents, Cents\).*checked/);
        assert.match((await at('hover','cost(n)')).contents.value,/Cents cost\(int x\)/);
        const labels = (await at('completion','units')).map(s=>s.label);
        assert(labels.includes('units') && !labels.includes('op_Addition'));
        assert.equal((await at('definition','units')).range.start.character,text[2].indexOf('units;'));
    };
    try {
        for (const [i,doc] of docs.entries())
            await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,languageId:'monadsharp',text:text[i]}});
        await bind(true);
        await resolved();
        const price = text[2];
        await change(2,price.replace('public record','private int Value(){return 1;} public record'));
        await bind(true);
        await resolved();
        await change(2,price.replace('public static Cents operator +(Cents a,Cents b)',
            'public operation Cents op_Addition(Cents b)').replace('a.units','self.units'));
        await bind(false);
        for (const method of ['definition','hover'])
            assert.equal(await at(method,'+Cents'),null);
        await change(2,price);
        await bind(true);
        await resolved();
        console.log('PASS exact operator hover, moved declaration, invalidated choice, local result and recovery');
    } finally {
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        for (const doc of docs) await session.sendNotification('textDocument/didClose',{textDocument:doc});
    }
};
