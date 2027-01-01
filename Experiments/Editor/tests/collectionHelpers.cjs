// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

// A different variable on each declaration, two fields, and the letter T
// in the template name expose accidental substitution by text replacement.
const source = `namespace Stock;
private record Tray<E> { E low; E high; }
private record Rate { int cents; }
private A At<A>(Tray<A> items, int i, A fallback) {
    return if (i == 0) { items.low } else { if (i == 1) { items.high } else { fallback } };
}
private Tray< /* 🎸 */ T> With<T>(Tray<T> items, int i, T value) {
    return Tray<T>(if (i == 0) { value } else { items.low }, if (i == 1) { value } else { items.high });
}
private B Head<B>(Tray<B> pair, B next) { return With<B>(pair, 0, next).low; }
private const Tray<int> Prices = With<int>(Tray<int>(2, 4), 1, 9);
private const int Saved = At<int>(Prices, 1, 0);
public int main(int n) {
    var picked = At<Rate>(With<Rate>(Tray<Rate>(Rate(3), Rate(5)), n, Rate(7)), n, Rate(Saved)).cents;
    var other = At<Tray<int>>(Tray<Tray<int>>(Prices, Prices), n, Prices).high;
    return picked + other + With<int>(Prices, 0, n).low + Head<int>(Prices, Saved);
}`;

module.exports = async function collectionHelpers({session, updates, open, change, query, send, check, at}) {
    let file = await open('Tray.gv',source,true);
    const hover = async token => (await query('hover',file,token))?.contents.value;
    const describe = () => send('profile',{textDocument:file.doc, describeEntry:true,
        expectedManifest:JSON.stringify({schema:'give.project.v3',source:'Tray.gv'})});
    const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
    async function definition(from,to) {
        const location = await query('definition',file,from);
        assert.equal(location?.uri,file.doc.uri,from);
        assert.deepEqual(location.range.start,at(file,to),from);
    }
    async function proposals(token) {
        const items = await query('completion',file,token);
        assert.doesNotMatch(JSON.stringify(items),/\.of_|G4_Tray_/);
        return Object.fromEntries(items.map(s=>[s.label,s.detail]));
    }
    async function verified() {
        await check(file,'Saved','int','9',file,'Saved)).cents');
        assert.equal(await hover('Tray< /*'),'Give · record Tray<T> · open');
        assert.equal(await hover('Tray<T> items'),'Give · record Tray<T> · open');
        assert.equal(await hover('T> With'),'Give · open type parameter T of With<T>');
        assert.equal(await hover('Tray<T>(if'),'Give · Tray<T>(T low, T high) · open');
        assert.equal(await hover('items.low'),'Tray<A> items');
        assert.equal(await hover('low }'),'Give · A Tray<A>.low');
        assert.equal(await hover('With<B>'),'Give · Tray<B> With<B>(Tray<B> items, int i, B value) · open forwarding');
        assert.equal(await hover('low; }'),'Give · B Tray<B>.low');
        assert.equal(await hover('With<Rate>'),'Give · Tray<Rate> With<Rate>(Tray<Rate> items, int i, Rate value) · closed');
        assert.equal(await hover('At<Tray<int>>'),
            'Give · Tray<int> At<Tray<int>>(Tray<Tray<int>> items, int i, Tray<int> fallback) · closed');
        assert.equal(await hover('cents;\n    var'),'Give · int Rate.cents');
        assert.equal(await hover('high;\n    return'),'Give · int Tray<int>.high');
        assert.equal(await hover('low +'),'Give · int Tray<int>.low');
        for (const [from,to] of [['Tray< /*','Tray<E>'],['T> With','T>(Tray<T>'],['T> items','T>(Tray<T>'],
            ['T>(if','T>(Tray<T>'],['A> items','A>(Tray<A>'],['With<Rate>','With<T>'],['low }','low; E'],
            ['low; }','low; E'],['high;\n    return','high; }'],['low +','low; E'],['cents;\n    var','cents; }']])
            await definition(from,to);
        const refs = await session.sendRequest('textDocument/references',{textDocument:file.doc,
            position:at(file,'T> With'),context:{includeDeclaration:true}});
        assert.deepEqual(refs.map(r=>r.range.start),['T> With','T>(Tray<T>','T> items','T value','T>(if'].map(s=>at(file,s)));
        const sig = await query('signatureHelp',file,'Rate(7)');
        assert.equal(sig.signatures[0].label,'Tray<Rate> With<Rate>(Tray<Rate> items, int i, Rate value)');
        assert.equal(sig.activeParameter,2);
        assert.equal((await proposals('low }')).high,'A · Tray<A> field');
        assert.equal((await proposals('low +')).high,'int · Tray<int> field');
        assert.deepEqual(Object.keys(await proposals('T> With')),['T']);
        const types = await proposals('Tray<A> items');
        assert.equal(types.Tray,'record Tray<A>');
        assert(types.int && types.A && types.bool && !types.Rate && !types.bytes);
        assert(!types.T && !types.B && !types.E);
        const closed = await proposals('Rate>(With');
        assert.equal(closed.Tray,'Local record Tray<E>');
        assert(closed.Rate && !closed.T && !closed.A && !closed.B && !closed.E);
    }
    let latest;
    const save = update => { if (update.uri === file.doc.uri) latest = update; };
    updates.on('update',save);
    try {
        assert.equal((await describe()).output,'int');
        await verified();
        await change(file,source.replace('Tray<A> items','Tray<Rate> items'));
        await assert.rejects(describe(),e=>e.code===-32803);
        assert.equal(latest.diagnostics[0].code,'GV2085');
        assert.match(await hover('Tray<Rate> items'),/unverified/);
        assert.equal(await hover('cents;\n    var'),undefined);
        await change(file,source);
        await verified();

        // Explicit source packages use open files without adjacent projects.
        file = await open('Library.gv',source);
        assert((await bind(file)).valid);
        await verified();
        await change(file,source.replace('items.low','items.absent'));
        assert.match(await hover('With<Rate>'),/unverified/);
        assert.equal(latest.version,file.doc.version);
        assert.equal(latest.diagnostics[0].code,'GV2082');
        assert.deepEqual(latest.diagnostics[0].range.start,at(file,'absent'));
        assert.equal(await hover('low +'),undefined);
        assert.equal(await query('definition',file,'low +'),null);
        assert.equal((await proposals('low +')).high,undefined);
        await change(file,'// repaired\r\n'+source);
        await change(file,'',true);
        await verified();
        await bind();
    } finally { updates.off('update',save); }
    console.log('PASS Give open collection types, closed calls, selectors and unsaved package repair');
};
module.exports.source = source;
