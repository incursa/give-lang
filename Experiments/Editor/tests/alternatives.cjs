// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');

module.exports = async function alternatives({edit,query,request,tokens,at}) {
    const source = [
        'namespace Dispatch;',
        '// 📦 Cases deliberately use the same local name.',
        'public union Route { Pick(int code); Wait(int seconds); None(); }',
        'public int main(int n) {',
        '    var route = if (n < 0) { Route.None() } else { Route.Pick(n) };',
        '    return route switch {',
        '        Pick(value) => value + 1,',
        '        Wait(value) => value * 2,',
        '        None() => -1',
        '    };',
        '}'
    ].join('\r\n');
    await edit(source);
    const definition=async (site,delta=0)=>(await query('definition',site,delta))?.range.start;
    assert.deepEqual(await definition('Pick(n)'),at('Pick(int'));
    assert.deepEqual(await definition('Pick(value)'),at('Pick(int'));
    assert.deepEqual(await definition('None() =>'),at('None();'));
    assert.deepEqual(await definition('Route.None'),at('Route {'));
    assert.deepEqual(await definition('value +'),at('Pick(value)',5));
    assert.deepEqual(await definition('value *'),at('Wait(value)',5));
    assert.match((await query('hover','Pick(value)')).contents.value,/Route\.Pick\(int code\)/);
    assert.match((await query('hover','value +')).contents.value,/int value/);
    assert.match((await query('signatureHelp','Pick(n)',5)).signatures[0].label,/Route\.Pick\(int code\)/);
    const complete=await query('completion','Pick(n)');
    assert.deepEqual(complete.map(x=>x.label).sort(),['None','Pick','Wait']);
    const refs=async (fragment)=>request('references',{position:at(fragment),context:{includeDeclaration:true}});
    assert.equal((await refs('value +')).length,2);
    assert.equal((await refs('Pick(value)')).length,3);
    assert.equal(await query('prepareRename','Pick(value)'),null);
    const marks=await tokens();
    assert.equal(marks.filter(s=>s[0]==='Pick' && s[1]==='function').length,3);
    assert.equal(marks.filter(s=>s[0]==='value' && s[1]==='variable').length,4);
    assert.deepEqual(marks.filter(s=>['union','switch'].includes(s[0])).map(s=>s[1]),['keyword','keyword']);
    const errors=await edit(source.replace('None();','None(); Lost();'),false);
    assert(errors.some(d=>d.code==='GV2136' && /Lost/.test(d.message)));
    assert.deepEqual(await tokens(),[]);
    assert.equal(await query('definition','Pick(value)'),null);
    await edit(source);
    assert.deepEqual(await definition('Pick(value)'),at('Pick(int'));
    // A function and a second type can reuse a case name. Neither owns
    // this switch label, even while the source is incomplete.
    const overlap = source + '\r\nprivate int Pick(int x) { return x; }\r\n' +
        'public union Status { Pick(string name); }\r\n' +
        'public int Other(int m) { return Pick(m); }';
    await edit(overlap);
    assert.deepEqual(await definition('Pick(m)'),at('Pick(int x)'));
    assert.deepEqual(await definition('Pick(value)'),at('Pick(int code)'));
    assert.equal((await refs('Pick(m)')).length,2);
    assert.equal((await refs('Pick(value)')).length,3);
    await edit(overlap.replace('None();','None(); Lost();'),false);
    assert.equal(await query('definition','Pick(value)'),null);
    assert.equal(await query('definition','Pick(n)'),null);
    assert.equal(await query('hover','Pick(value)'),null);
    assert.equal(await query('signatureHelp','Pick(n)',5),null);
    const wide = overlap.replace('public union Route',require('./wideUnionSource.cjs')+'public union Route');
    async function verifyWide() {
        assert.deepEqual(await definition('Pick(value)'),at('Pick(int code)'));
        assert.deepEqual(await definition('Pick(n)'),at('Pick(int code)'));
        assert.deepEqual(await definition('Pick(m)'),at('Pick(int x)'));
        assert.match((await query('hover','Pick(value)')).contents.value,/Route\.Pick\(int code\)/);
        assert.match((await query('signatureHelp','Pick(n)',5)).signatures[0].label,/Route\.Pick\(int code\)/);
        const uses = await refs('Pick(value)');
        assert.deepEqual(new Set(uses.map(r=>r.range.start)),
            new Set([at('Pick(int code)'),at('Pick(n)'),at('Pick(value)')]));
        assert.equal((await refs('Pick(m)')).length,2);
        assert.equal(await query('prepareRename','value +'),null);
        assert.deepEqual(await request('formatting',{options:{tabSize:2,insertSpaces:true}}),[]);
        assert(!(await tokens()).some(([word])=>word==='Pick'));
    }
    await edit(wide);
    await verifyWide();
    const missing = await edit(wide.replace('None();','None(); Lost();'),false);
    assert(missing.some(d=>d.code==='GV2136'));
    assert.equal(await query('definition','Pick(value)'),null);
    assert.equal(await query('hover','Pick(value)'),null);
    assert.equal(await query('signatureHelp','Pick(n)',5),null);
    assert.deepEqual(await refs('Pick(value)'),[]);
    await edit('// moved\r\n'+wide);
    await verifyWide();
    await edit(source);
    console.log('PASS closed alternatives, local arm bindings, definition, signature, completion and repair');
};
