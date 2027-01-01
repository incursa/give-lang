// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

// Exercise in-memory Give drafts through the real stdio connection in giveLanguage.
module.exports = async function textComposition({edit,query,request,tokens,apply,at}) {
    const hover = async (word,delta=0)=>(await query('hover',word,delta))?.contents.value;
    const actions = (range,extra={})=>request('codeAction',{range,context:{diagnostics:[],only:['quickfix']},...extra});
    const pluses = async ()=>(await tokens()).filter(([name])=>name==='+');
    const source = 'string main(int n){\r\n' +
        '    int count = n + 1;\r\n' +
        '    var label = if(n > 0) { "💡 " + count } else { "none" };\r\n' +
        '    text title = label + "!" + (count + 1);\r\n' +
        '    return title;\r\n}';
    await edit(source);
    const append = /text \+ int → text[\s\S]*FormatInt/;
    assert.match(await hover('+ count'),append);
    assert.match(await hover('+ (count'),append);
    for (const word of ['+ 1;', '+ "!"', '+ 1)']) assert.equal(await hover(word),undefined);
    assert.deepEqual(await pluses(),[['+','operator',0],['+','operator',0]]);
    assert.equal(await query('definition','+ count'),null);
    assert.deepEqual((await query('definition','count }')).range.start,at('count ='));
    assert.match(await hover('var label'),/inferred string label/);
    assert.equal(await hover('label +'),'string label');
    assert.equal(await hover('title;'),'text title');
    const items = await query('completion','title;');
    assert.equal(items.find(i=>i.label==='label').detail,'string');
    assert.equal(items.find(i=>i.label==='title').detail,'text');
    assert.match(items.find(i=>i.label==='FormatInt').documentation,/FormatInt\(n\) \+/);
    assert.deepEqual(await actions({start:at('int count'),end:at('title;',6)}),[]);

    const invalid = source.replace('int count = n + 1','long count = n + 1');
    const problems = await edit(invalid,false);
    const mismatch = problems.find(d=>d.code==='MS5108');
    assert(mismatch,JSON.stringify(problems));
    assert.deepEqual(mismatch.range,{start:at('count }'),end:at('count }',5)});
    assert.deepEqual(await actions(mismatch.range),[]);
    assert.deepEqual(await pluses(),[]);
    assert.equal(await hover('+ count'),undefined);
    assert.equal(await hover('var label'),undefined);
    await edit('// 💡 Shifted\r\n'+source);
    assert.match(await hover('+ count'),append);
    assert.match(await hover('var label'),/inferred string label/);

    await edit('int main(){byte cost=256;return cost;}',false);
    assert.match(await hover('cost;'),/declared byte cost.*unverified/);
    assert.equal((await query('completion','cost;')).find(i=>i.label==='cost').detail,'byte');

    const reverse = 'string main(int n){return (n + 1) + " units";}';
    const [error] = await edit(reverse,false);
    assert.equal(error.code,'MS5108');
    const [fix] = await actions(error.range);
    const [change] = fix.edit.documentChanges;
    assert.equal(change.edits[0].newText,'FormatInt((n + 1))');
    await edit(apply(change.edits));
    await assert.rejects(actions(error.range,{textDocument:change.textDocument}),e=>e.code===-32801);
    assert.deepEqual(await actions(error.range),[]);
    const help=await query('signatureHelp','FormatInt(',10);
    assert.equal(help.signatures[0].label,'text FormatInt(int value)');
    assert.equal(help.activeParameter,0);

    for (const bad of [
        'text main(bool b){return "value " + b;}',
        'text main(byte b){return "value " + b;}',
        'text main(int n){return n + " items" + true;}',
        'text main(int n){return "items " + n + false;}',
        'text main(int n){return "items " + (n + true);}',
        'int main(int n){int label="items " + n;return n;}'
    ]) {
        const errors=await edit(bad,false);
        for (const issue of errors) assert.deepEqual(await actions(issue.range),[],bad);
        assert.deepEqual(await pluses(),[]);
    }
    await edit('text main(int n){return "a" + n + n + \'!\';}');
    assert.deepEqual(await pluses(),[['+','operator',0],['+','operator',0]]);
    await edit('record Cents{int units;public static Cents operator +(Cents a,Cents b){return Cents(a.units+b.units);}} '+
        'text main(int n){var p=Cents(n);return "💡 " + (p+Cents(1)).units;}');
    assert.match(await hover('+Cents(1)'),/Cents\.operator/);
    assert.match(await hover('+ (p'),append);
    assert.deepEqual(await pluses(),[['+','operator',0]]);
    console.log('PASS typed locals, conditional and chained text appends, checked hints, reverse-only edits and stale suppression');
};
