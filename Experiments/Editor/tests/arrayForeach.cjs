// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function arrayForeach({edit,query,request,tokens,apply,at,rename}) {
    const hover = async (key,delta=0)=>(await query('hover',key,delta))?.contents.value;
    const labels = async (key,delta=0)=>(await query('completion',key,delta)).map(i=>i.label);
    const actions = (range,extra={})=>request('codeAction',{range,context:{diagnostics:[],only:['quickfix']},...extra});
    const refs = async key=>(await request('references',{position:at(key),context:{includeDeclaration:true}})).map(r=>r.range.start);
    const target = async (key,decl)=>assert.deepEqual((await query('definition',key))?.range.start,at(decl),key);
    const rows = 'namespace Costs;\r\nprivate record Rate { int cents; }\r\nprivate record Other { int cents; }\r\n' +
        'public int main(int n){var rows=Append(Rate[](),Rate(n));var total=0;\r\n' +
        '    foreach(Rate row in rows){total+=row.cents;}\r\n    return total;}';
    await edit(rows.slice(0,rows.indexOf('Rate row')),false);
    assert((await labels('foreach(',8)).includes('Rate'));
    const replacement = rows.replace('total+=','rows=ReplaceAt(rows,0,Rate(0));total+=');
    // Both the single-state projection and a multi-statement loop must use
    // the original item and field sites, even as the array local is replaced.
    for (const body of [rows,replacement]) {
        await edit(body);
        await target('Rate row','Rate {');
        await target('row.cents','row in');
        await target('cents;}\r','cents; }');
        await target('rows){','rows=');
        assert.match(await hover('foreach'),/original Rate\[\].*read-only.*unchanged/);
        assert.match(await hover('Rate row'),/declared Rate row.*read-only element of Rate\[\]/);
        assert.equal(await hover('row.cents'),'Rate row');
        assert.match(await hover('cents;}\r'),/int Rate\.cents/);
        assert.deepEqual((await labels('foreach(',8)).sort(),['Rate','var']);
        assert.deepEqual(await labels('row.cents',4),['cents']);
        assert(!(await labels('return total',7)).includes('row'));
        assert.deepEqual(await refs('Rate row'),[at('Rate {'),at('Rate[]'),at('Rate(n)'),at('Rate row'),
            ...(body===replacement ? [at('Rate(0)')] : [])]);
        assert.deepEqual(await refs('cents;}\r'),[at('cents; }'),at('cents;}\r')]);
        assert.deepEqual((await tokens()).filter(t=>t[0]==='row'),[['row','variable',6],['row','variable',4]]);
        const [local]=(await rename('row.cents','entry')).documentChanges;
        assert.equal(apply(local.edits),body.replace('row in','entry in').replace('row.cents','entry.cents'));
        await edit(apply(local.edits));
    }
    for (const [element,value] of [['char',"'🎸'"],['int','512']]) {
        for (const annotation of [element,'var']) {
            await edit('int main(){var sum=0;foreach('+annotation+' n in Append('+element+'[](),'+value+')){sum+=(int)n;}return sum;}');
            assert((await hover('foreach')).includes(element+'[]'));
            const description=await hover(annotation+' n in');
            assert(description.includes(element+' n') && description.includes(element+'[]'));
            assert.doesNotMatch(description,/byte from|byte sequence|Read a string/);
            assert.equal(await hover('n;}'),element+' n');
            await target('n;}','n in');
        }
    }
    // Switching receiver kind with the same scalar item must change the advice.
    await edit('int main(){var x=0;foreach(var n in Byte(7)){x+=n;}return x;}');
    assert.match(await hover('var n in'),/one byte/);
    await edit('int main(){var x=0;foreach(var n in "A"){x+=(int)n;}return x;}');
    assert.match(await hover('var n in'),/one Unicode scalar/);

    const mut = 'void Inc(mut int v){v++;} int main(){var total=0;foreach(int item in Append(int[](),10)){Inc(mut total);total+=item;}return total;}';
    await edit(mut);
    assert.deepEqual(await labels('mut total',4),['total']);
    const invalidMut=await edit(mut.replace('mut total','mut item'),false);
    for (const issue of invalidMut) assert.deepEqual(await actions(issue.range),[]);

    const wrong = rows.replace('Rate row','Other /* 🎸 */ row');
    const [issue] = await edit(wrong,false);
    assert.equal(issue.code,'GV2034');
    assert.deepEqual(issue.range,{start:at('Other /*'),end:at('Other /*',5)});
    assert.match(await hover('Other /*'),/unverified/);
    assert.equal(await query('definition','Other /*'),null);
    assert.equal(await query('definition','cents;}\r'),null);
    assert.deepEqual(await tokens(),[]);
    const [fix] = await actions(issue.range);
    const [change] = fix.edit.documentChanges;
    assert.deepEqual(change.edits,[{range:issue.range,newText:'var'}]);
    const correct = apply(change.edits);
    assert.equal(correct,wrong.replace('Other /*','var /*'));
    await edit('// moved 🎸\r\n'+correct);
    await assert.rejects(actions(issue.range,{textDocument:change.textDocument}),e=>e.code===-32801);
    assert.match(await hover('var /*'),/inferred Rate row.*Rate\[\]/);
    await target('cents;}\r','cents; }');
    assert.deepEqual(await labels('row.cents',4),['cents']);
    for (const bad of [wrong.replace('return total;','return false;'),wrong.replace('Other /*','Missing /*'),
        wrong.replace('return total;','return total'), rows.replace('total+=','row=Rate(0);total+=')]) {
        const errors = await edit(bad,false);
        for (const e of errors) assert.deepEqual(await actions(e.range),[],bad);
        assert.equal(await query('definition','cents;}\r'),null);
        assert.doesNotMatch(await hover('foreach')??'',/Rate\[\]/);
    }
    // Replacing the source is legal. A bad annotation alone must not
    // make that binding unwritable or mask a real error in the body.
    const mismatch = replacement.replace('Rate row','Other row');
    const problems = await edit(mismatch,false);
    assert.deepEqual(problems.map(d=>d.code),['GV2034']);
    const range = {start:at('Other row'),end:at('Other row',5)};
    assert.deepEqual(problems[0].range,range);
    const fixes = await actions(range);
    assert.deepEqual(fixes.map(f=>f.title),['Infer the foreach item type with var']);
    const [repair] = fixes[0].edit.documentChanges;
    assert.deepEqual(repair.edits,[{range,newText:'var'}]);
    const repaired = apply(repair.edits);
    assert.equal(repaired,replacement.replace('Rate row','var row'));
    await edit(repaired);
    assert.match(await hover('var row in'),/inferred Rate row.*Rate\[\]/);
    await target('cents;}\r','cents; }');
    await target('rows=ReplaceAt','rows=');
    for (const [body,code] of [['n=3;','GV2035'],['total+=missing;','MS5105']]) {
        const invalid = mismatch.replace('total+=row.cents;',body);
        const issues = await edit(invalid,false);
        assert.deepEqual(issues.map(d=>d.code),['GV2034',code]);
        assert.deepEqual(await actions(range),[]);
        await assert.rejects(actions(range,{textDocument:repair.textDocument}),e=>e.code===-32801);
        const remaining = await edit(invalid.replace('Other row','var row'),false);
        assert.deepEqual(remaining.map(d=>d.code),[code]);
        assert.deepEqual(await actions(remaining[0].range),[]);
    }
    await edit('// repair\r\n'+rows);
    await target('Rate row','Rate {');
    await target('cents;}\r','cents; }');

    // A nominal array can carry its length and nested constructor checks
    // independently of the payload. Only source declarations are selectable.
    const rates = 'namespace Learn;\nprivate record Rate {int cents; requires Positive;}\n' +
        'private bool Positive(int cents){return cents>0;}\n';
    const single = rates+'public int main(int n){var rows=Append(Rate[](),Rate(n));';
    const nested = rates+'private record Box {Rate item; int tag;}\n' +
        'public int main(int n){var rows=Append(Box[](),Box(Rate(n),42));' +
        'var saved=Append(Rate[](),rows[^1].item);';
    for (const [head,type,selector] of [[single,'Rate','cents'],[nested,'Box','item.cents']]) {
        const program = head+'var size=Count(rows);var last=rows[^1];var total=0;\n' +
            'foreach(var row in rows){total+=row.'+selector+';}\nreturn size+last.'+selector+'+total' +
            (type==='Box' ? '+Count(saved);}' : ';}');
        await edit(program);
        assert.equal(await hover('Count(rows)'),'Give · int Count('+type+'[] items)');
        assert.equal(await query('definition','Count(rows)'),null);
        assert((await hover('[^1]')).includes('one element of '+type+'[]'));
        assert.match(await hover('^1'),/last element.*Bounds/);
        assert.equal(await hover('last.'),type+' last');
        assert((await hover('foreach')).includes('original '+type+'[]'));
        assert.deepEqual((await labels('row.',4)).sort(),type==='Rate'?['cents']:['item','tag']);
        await target('rows[^1]','rows=Append');
        await target('Rate(n)','Rate {');
        await target('cents;}\n','cents; requires');
        if (type==='Box') {
            assert.equal(await hover('Count(saved)'), 'Give · int Count(Rate[] items)');
            await target('item);','item; int');
            await target('item.cents','item; int');
        }
        for (const name of ['length','c0','c3']) {
            const bad=program.replace('Count(rows)','rows.'+name);
            const errors=await edit(bad,false);
            assert(errors.some(d=>d.code==='MS5100' && d.message.includes(name)));
            assert.equal(await query('definition','rows.'+name,5),null);
            assert.equal(await hover('rows.'+name,5),undefined);
            assert(!(await labels('rows.'+name,5)).includes(name));
        }
    }
    for (const [item,fault] of [['Rate(0)','Contract'],['Rate[]()[^1]','Bounds']]) {
        const errors=await edit(rates+'private const int Total=Count(Append(Rate[](),'+item+'));' +
            'public int main(){return Total;}',false);
        assert.deepEqual(errors.map(e=>e.code),['GV2015']);
        assert(errors[0].message.includes('('+fault+')'));
        assert.deepEqual(errors[0].range.start,at('Count(Append'));
    }
    console.log('PASS owned array foreach bindings, immutable elements, replacement, type and field navigation, stale fixes and repair');
};
