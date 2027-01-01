// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function predicateTheorems({
    read,open,change,query,send,refs,diagnostics,bind,hover,target,predicates
}) {
    const load = name=>read('predicates/'+name);
    const fixture = name=>open(name+'.gv',load(name+'.gv'));
    const colocated = await fixture('Colocated');
    const manifest = load('Colocated.gv.json');
    assert((await send('giveProject',{textDocument:colocated.doc,manifest})).valid,JSON.stringify(diagnostics(colocated)));
    await target(colocated,'ForAll<int>',colocated,'ForAll<T>');
    await target(colocated,'InBounds<int>',colocated,'InBounds<T>');
    await target(colocated,'predicate(j)',colocated,'predicate)');
    assert.equal(await hover(colocated,'predicate(j)'),'bool(int) predicate');
    assert.equal((await query('signatureHelp',colocated,'j))')).signatures[0].label,'bool predicate(int)');
    assert.match(await hover(colocated,'OrdinalRead('),/inferred proof/);
    await assert.rejects(send('profile',{textDocument:colocated.doc,expectedManifest:manifest,describeEntry:true}),
        e=>e.code===-32803 && /no executable/.test(e.message));

    // User-defined spellings and a new callback parameter. Neither name is a primitive.
    const renamed = colocated.text.replaceAll('ForAll','Each').replaceAll('InBounds','Valid').replaceAll('predicate','accepts');
    await change(colocated,renamed);
    await target(colocated,'Each<int>',colocated,'Each<T>');
    await target(colocated,'Valid<int>',colocated,'Valid<T>');
    await target(colocated,'accepts(j)',colocated,'accepts)');
    assert.deepEqual(diagnostics(colocated),[]);

    const laws = await fixture('RateLaws');
    const indices = await fixture('ImportedOrdinals');
    const runtime = await fixture('RateChecks');
    const build = await fixture('BuildChecks');
    const files = [predicates,laws,indices,runtime,build];
    const group = await bind(...files);
    assert(group.valid && group.entries===6,JSON.stringify(files.flatMap(diagnostics)));
    const signature = 'bool ForAll<int>(int[] values, bool(int) predicate)';
    for (const client of [laws,indices,runtime,build]) {
        await target(client,'ForAll<int>',predicates,'ForAll<T>');
        assert.equal(await hover(client,'ForAll<int>'),'Give · '+signature+' · closed');
    }
    const help = await query('signatureHelp',laws,'(int row)');
    assert.equal(help.signatures[0].label,signature);
    assert.equal(help.activeParameter,1);
    assert.deepEqual((await refs(laws,'ForAll<int>')).sort(),(await refs(predicates,'ForAll<T>')).sort());
    assert.equal((await refs(predicates,'ForAll<T>',false)).length,10);
    assert.equal((await refs(predicates,'predicate(j)')).length,2);
    await target(laws,'row] == row + 7',laws,'row) => rates[row] == row + 7');
    await target(laws,'rates[row]',laws,'rates, int x');
    await target(runtime,'j] == j + j',runtime,'j) => Rates');
    await target(runtime,'j != first',runtime,'j) => j != first');
    await target(runtime,'first &&',runtime,'first, int divisor');
    await target(build,'i] == i',build,'i) => values');
    assert.equal((await refs(runtime,'j != first')).length,3);
    assert.match(await hover(runtime,'Doubled &&'),/true · const bool Doubled/);
    assert.match(await hover(build,'Stopped;'),/false · const bool Stopped/);

    // A type-correct true result supplies no evidence for this proof.
    const original = predicates.text;
    const opaque = original.replace(/for \(var j[\s\S]*?return true;/,'return true;');
    assert.notEqual(opaque,original);
    await change(predicates,opaque);
    assert.equal(await query('definition',laws,'ForAll<int>'),null);
    assert.equal(await hover(laws,'DoubleRate('),undefined);
    assert.deepEqual(await refs(laws,'ForAll<int>'),[]);
    assert(files.flatMap(diagnostics).some(d=>d.code==='GV2115' && /unknown/i.test(d.message)));
    await change(predicates,'// shifted 🎯\r\n'+original);
    await change(predicates,opaque,true);
    await target(laws,'ForAll<int>',predicates,'ForAll<T>');
    assert.match(await hover(laws,'DoubleRate('),/inferred proof/);

    const before = laws.text;
    for (const [bad,code] of [[before.replace('x + x','x + 42'),'GV2115'],
        [before.replace('row) =>','x) =>'),'GV2111']]) {
        await change(laws,bad);
        assert.equal(await hover(laws,'DoubleRate('),undefined);
        assert.equal(diagnostics(laws)[0]?.code,code);
    }
    await change(laws,before);
    await target(laws,'InBounds<int>',predicates,'InBounds<T>');
    assert.deepEqual(files.flatMap(diagnostics),[]);
    await bind();
    console.log('PASS ordinary predicate navigation in proofs, callbacks, const and runtime, unknown and repair');
};
