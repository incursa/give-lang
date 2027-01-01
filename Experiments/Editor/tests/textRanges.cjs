// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function textRanges({edit,query,request,tokens,apply,at,rename}) {
    const hover = async (word,delta=0)=>(await query('hover',word,delta))?.contents.value;
    const detail = async (word,delta,label)=>(await query('completion',word,delta)).find(i=>i.label===label)?.detail;
    const range = /text.*Unicode scalar range.*end excluded.*CodePointCount.*Bounds/;
    const input = 'text main(text s){\r\n    int start=0; var end=CodePointCount(s);\r\n' +
        '    var part=s[start..end]; // 🎸\r\n    return part;\r\n}';
    await edit(input);
    for (const [key,delta] of [['[',0],['..',0],['..',1],[']',0]]) {
        assert.match(await hover(key,delta),range);
        assert.equal(await query('definition',key,delta),null);
    }
    assert.match(await hover('var part'),/inferred string part/);
    assert.equal(await hover('part;'),'string part');
    assert.deepEqual((await query('definition','s[')).range.start,at('s)'));
    assert.deepEqual((await query('definition','start..')).range.start,at('start='));
    assert.deepEqual((await query('definition','end]')).range.start,at('end='));
    assert.deepEqual((await query('definition','part;')).range.start,at('part='));
    assert.match(await detail('[',1,'..'),/text range.*scalar/);
    assert.match(await detail('..',2,'^'),/Unicode scalar.*end boundary/);
    const [changed]=(await rename('end]','limit')).documentChanges;
    assert.equal(apply(changed.edits),input.replaceAll('end','limit'));
    await edit(apply(changed.edits));

    const fromEnd = 'string main(string s){var tail=s[^2..^0];return tail[..^1];}';
    await edit(fromEnd);
    for (const key of ['^2','^0','^1']) assert.match(await hover(key),/text range.*Unicode scalar.*end boundary/);
    for (const slice of ['[..]','[1..]','[..1]','[1..1]','[^1..]','[..^0]']) {
        await edit('text main(){return "🎸é"'+slice+';}');
        assert.match(await hover('..'),range);
    }
    await edit('text main(text s){int i=1;return if(i>0){s[..i]}else{s[i..]};}');
    assert.match(await hover('..i'),range);
    assert.match(await hover('..]'),range);
    assert.deepEqual((await query('definition','i]')).range.start,at('i=1'));
    assert.deepEqual((await query('definition','i..')).range.start,at('i=1'));
    await edit('char main(text s){return s[1..][^1];}');
    assert.match(await hover('..'),range);
    assert.match(await hover('[^1'),/char.*one Unicode scalar/);
    assert.match(await hover('^1'),/last Unicode scalar.*\^0 fails/);
    await edit('int main(bytes b){var part=b[..^0];return part[^1];}');
    assert.match(await hover('..'),/view.*byte range.*Retain/);
    assert.match(await hover('^0'),/current end.*end boundary/);
    assert.match(await hover('[^1'),/int.*one byte/);
    assert.match(await hover('^1'),/last byte.*\^0 fails/);
    assert.equal(await hover('part['),'view part');
    assert.match(await detail('[',1,'..'),/byte range/);

    // An endpoint error points to the expression in UTF-16 coordinates, not
    // the caret or range. No obsolete range or inferred type survives it.
    const bad = input.replace('s[start..end]','("🎸"+s)[start..^Widen(end)]');
    const issues = await edit(bad,false);
    const error = issues.find(d=>d.code==='GV2032');
    assert.match(error.message,/Narrow/);
    assert.deepEqual(error.range,{start:at('Widen(end)'),end:at('Widen(end)',10)});
    assert.deepEqual(await request('codeAction',{range:error.range,context:{diagnostics:[]}}),[]);
    assert.deepEqual(await tokens(),[]);
    for (const key of ['..','^Widen','var part']) assert.equal(await hover(key),undefined);
    assert.equal(await query('prepareRename','start..'),null);
    await edit('// shifted\r\n'+input);
    assert.match(await hover('..'),range);
    assert.deepEqual((await query('definition','end]')).range.start,at('end='));
    for (const [invalid,code] of [
        ['text main(text s){return s[true..];}','GV2032'],
        ['text main(text s){return s[^..];}','GV2030'],
        ['char main(text s){return s[..];}','MS5109'],
        ['bytes main(bytes b){return b[..];}','MS5109']
    ]) {
        const errors=await edit(invalid,false);
        assert(errors.some(d=>d.code===code),JSON.stringify(errors));
        assert.equal(await hover('..'),undefined);
    }
    console.log('PASS half-open text ranges, Unicode scalar and byte semantics, endpoint navigation, stale withdrawal and repair');
};
