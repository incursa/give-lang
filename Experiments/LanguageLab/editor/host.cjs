// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

async function until(label, test) {
    for (let i = 0; i < 160; i++) {
        if (await test()) return;
        await new Promise(resolve => setTimeout(resolve, 100));
    }
    throw new Error('Timed out waiting for ' + label);
}

exports.run = async () => {
    const api = require('vscode');
    const command = (name, ...args) => api.commands.executeCommand(name, ...args);
    const here = process.env.GIVE_LAB_TEST;
    async function open(name) {
        const doc = await api.workspace.openTextDocument(api.Uri.file(path.join(here, name + '.gvx')));
        await api.window.showTextDocument(doc, {preview:false});
        assert.equal(doc.languageId, 'give-lab');
        return doc;
    }
    const pricing = await open('Pricing'), offers = await open('Offers'), counter = await open('Counter');
    const start = await command('giveLab.check');
    assert.equal(start?.app, 'Counter', JSON.stringify(start?.diagnostic));
    assert.equal(start.entries.length, 5);
    function at(doc, token, offset = 0) {
        const n = doc.getText().indexOf(token);
        assert.notEqual(n, -1, token);
        return doc.positionAt(n + offset);
    }
    function targets(doc, token, delta) {
        return command('vscode.executeDefinitionProvider', doc.uri, at(doc, token, delta));
    }
    function expectTarget(results, doc, token, delta) {
        assert(results.some(t => (t.uri ?? t.targetUri).toString() === doc.uri.toString() &&
            (t.range ?? t.targetSelectionRange).start.isEqual(at(doc, token, delta))), JSON.stringify(results));
    }
    async function complete(doc, prefix) {
        const list = await command('vscode.executeCompletionItemProvider', doc.uri, at(doc, prefix, prefix.length));
        return list.items.filter(i => i.kind === api.CompletionItemKind.Property).map(i => i.label).sort();
    }
    const diagnostic = () => api.languages.getDiagnostics(counter.uri).find(d => d.source === 'Give Lab');
    const free = await targets(counter, '.IsFree', 2);
    expectTarget(free, offers, 'IsFree');
    const generic = await targets(pricing, 'item.Total', 6);
    expectTarget(generic, pricing, 'interface Priced {\n    int Total', 'interface Priced {\n    int '.length);
    expectTarget(generic, pricing, 'Total { get {');
    expectTarget(generic, pricing, 'Total { get; init; }');
    assert.equal(generic.length, 3, JSON.stringify(generic));
    const hover = await command('vscode.executeHoverProvider', pricing.uri, at(pricing, 'item.Total', 7));
    const description = hover.flatMap(h => h.contents.map(c => c.value ?? c)).join('\n');
    for (const word of ['Pricing.Line', 'Pricing.Priced', 'Pricing.Fee', 'getter', 'stored'])
        assert(description.includes(word), description);
    assert.deepEqual(await complete(pricing, 'item.'), ['Total']);
    assert.deepEqual(await complete(offers, 'item.'), ['IsFree', 'Quantity', 'Total', 'UnitPrice']);
    const editor = api.window.activeTextEditor;
    assert.equal(editor.document.uri.toString(), counter.uri.toString());
    const original = counter.getText();
    async function replace(from, to) {
        const where = at(counter, from);
        assert(await editor.edit(e => e.replace(new api.Range(where, where.translate(0, from.length)), to)));
    }
    await replace('.IsFree;', '.;');
    await until('missing property name', () => diagnostic()?.code === 'LAB101');
    assert.equal((await targets(counter, 'Describe(Open')).length, 0, 'stale definition');
    assert.deepEqual(await complete(counter, 'return Line(quantity, 125).'), ['IsFree', 'Quantity', 'Total', 'UnitPrice']);
    await replace('125).;', '125).IsFree;');
    await until('extension repair', async () => !diagnostic() && (await targets(counter, '.IsFree', 2)).length);
    await replace('Fee(amount)', '/* 🚲 */ Estimate(amount)');
    await until('explicit type mismatch', () => diagnostic()?.code === 'LAB221');
    assert.equal(counter.getText(diagnostic().range), 'Estimate');
    await replace('Describe<Fee>', 'Describe');
    await until('missing claim', () => diagnostic()?.code === 'LAB210');
    assert.equal(counter.getText(diagnostic().range), 'Describe');
    await replace('/* 🚲 */ Estimate(amount)', 'Fee(/* 🚲 */ false)');
    await until('UTF-16 type mismatch', () => diagnostic()?.code === 'LAB221');
    assert.equal(counter.getText(diagnostic().range), 'false');
    await replace('Describe(Fee(/* 🚲 */ false))', 'Describe<Fee>(Fee(amount))');
    await until('final repair', async () => !diagnostic() && (await targets(counter, '.IsFree', 2)).length);
    assert.equal(counter.getText(), original);
    assert.equal(await fs.readFile(counter.fileName, 'utf8'), original);
    const payments = await open('Payments'), checkout = await open('Checkout');
    const charge = await command('giveLab.check');
    assert.equal(charge?.app, 'Checkout', JSON.stringify(charge?.diagnostic));
    expectTarget(await targets(checkout, 'Accepted(id)', 2), payments, 'Accepted(string');
    expectTarget(await targets(checkout, 'Option.Some(n)', 8), payments, 'Some(T');
    assert.deepEqual(await complete(checkout, 'Option<int>.'), ['None', 'Some']);
    const paymentEditor = api.window.activeTextEditor;
    const label = 'Pending(seconds)';
    const issue = () => api.languages.getDiagnostics(checkout.uri).find(d => d.source === 'Give Lab');
    async function renameCase(old, name) {
        const where = at(checkout, old);
        assert(await paymentEditor.edit(e =>
            e.replace(new api.Range(where, where.translate(0, old.length)), name)));
    }
    await renameCase(label, 'Missing(seconds)');
    await until('unknown case', () => issue()?.code === 'LAB251');
    assert.equal(checkout.getText(issue().range), 'Missing');
    assert.equal((await targets(checkout, 'Accepted(id)', 2)).length, 0);
    await renameCase('Missing(seconds)', label);
    await until('case repair', async () => !issue() && (await targets(checkout, 'Accepted(id)', 2)).length);
    assert.equal(checkout.getText(), await fs.readFile(checkout.fileName, 'utf8'));
    const rules = await open('Projections'), billing = await open('Billing'), receipts = await open('Receipts');
    const view = await command('giveLab.check');
    assert.equal(view?.app, 'Receipts', JSON.stringify(view?.diagnostic));
    assert.deepEqual(await complete(receipts, 'item.'), ['Number', 'Total']);
    assert.deepEqual(await complete(receipts, 'Receipt.'), ['From']);
    expectTarget(await targets(receipts, 'Pick<Invoice', 2), rules, 'Pick<T, Keys>');
    const ruleHover = await command('vscode.executeHoverProvider', receipts.uri, at(receipts, 'Pick<Invoice', 2));
    assert(ruleHover.some(h => h.contents.some(c => (c.value ?? c).includes('Projections.Pick'))));
    expectTarget(await targets(receipts, 'Numbered &', 2), billing, 'Numbered {');
    expectTarget(await targets(receipts, 'Number, Total>', 10), billing, 'Total { get {');
    expectTarget(await targets(receipts, 'item.Total', 6), billing, 'Total { get; }');
    expectTarget(await targets(receipts, 'Receipt.From', 10), receipts, 'Receipt = Pick');
    const viewEditor = api.window.activeTextEditor;
    const viewIssue = () => api.languages.getDiagnostics(receipts.uri).find(d => d.source === 'Give Lab');
    async function field(from, to) {
        const where = at(receipts, 'Number, ' + from + '>', 8);
        assert(await viewEditor.edit(e => e.replace(new api.Range(where, where.translate(0, from.length)), to)));
    }
    await field('Total', 'Typo');
    await until('bad projection', () => viewIssue()?.code === 'LAB264');
    assert.equal(receipts.getText(viewIssue().range), 'Typo');
    await field('Typo', 'Total');
    await until('projection repair', async () => !viewIssue() && (await targets(receipts, 'item.Total', 6)).length);
    assert.equal(receipts.getText(), await fs.readFile(receipts.fileName, 'utf8'));
    const shop = await open('PrintShop');
    const print = await command('giveLab.check');
    assert.equal(print?.app, 'PrintShop', JSON.stringify(print?.diagnostic));
    expectTarget(await targets(shop, 'PickV2<Invoice', 2), shop, 'PickV2<Source');
    expectTarget(await targets(shop, 'Omit<Invoice', 2), rules, 'Omit<T, Keys>');
    expectTarget(await targets(shop, 'StaffNote>', 2), billing, 'StaffNote {');
    expectTarget(await targets(shop, 'Approved : Printable', 13), shop, 'Printable =');
    const facts = await open('FrameFacts'), delivery = await open('Delivery');
    const snapshot = await command('giveLab.check');
    assert.equal(snapshot?.app, 'Delivery', JSON.stringify(snapshot?.diagnostic));
    expectTarget(await targets(delivery, 'Snapshot<Frame>', 2), facts, 'Snapshot<T>');
    expectTarget(await targets(facts, 'Select<Summary>', 8), facts, 'Summary =');
    expectTarget(await targets(facts, 'ConsumedLength {', 2), delivery, 'ConsumedLength {');
    const metadataEditor = api.window.activeTextEditor;
    const snapshotIssue = () => api.languages.getDiagnostics(delivery.uri).find(d => d.source === 'Give Lab');
    async function replaceType(from, to) {
        const pos = at(delivery, from + ' StreamId');
        assert(await metadataEditor.edit(e => e.replace(new api.Range(pos, pos.translate(0, from.length)), to)));
    }
    await replaceType('long', 'int');
    await until('shape type error', () => snapshotIssue()?.code === 'LAB211');
    assert.equal(delivery.getText(snapshotIssue().range), 'Frame');
    await replaceType('int', 'long');
    await until('shape type repaired', async () => !snapshotIssue() && (await targets(delivery, 'Snapshot<Frame>', 2)).length);
    assert.equal(delivery.getText(), await fs.readFile(delivery.fileName, 'utf8'));
    await fs.writeFile(path.join(here, 'result'),
        'PASS Give Lab VS Code · projections, union case and extension navigation, two concrete witnesses, completions, unsaved UTF-16 edits and recovery\n');
};
