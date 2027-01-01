// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const execFile = require('node:util').promisify(require('node:child_process').execFile);

const root = path.resolve(__dirname, '../../..');
const entry = 'Display.main';

module.exports = async function readingsHost(api, until) {
    // Work exclusively on copies in the preview profile's private checkout.
    const dir = path.join(path.dirname(process.env.GIVE_PREVIEW_APP), 'readings');
    await fs.mkdir(dir);
    const cmd = (name, ...args) => api.commands.executeCommand(name, ...args);
    const show = doc => api.window.showTextDocument(doc, {viewColumn:api.ViewColumn.One, preview:false});
    async function open(name) {
        const folder = name === 'Series' ? 'Experiments/ArrayExamples' : 'examples/collections/readings';
        const source = path.join(root, folder, name + '.gv');
        const copy = path.join(dir, name + '.gv');
        for (const suffix of ['.json', '']) await fs.copyFile(source + suffix, copy + suffix);
        const doc = await api.workspace.openTextDocument(api.Uri.file(copy));
        await show(doc);
        return doc;
    }
    const series = await open('Series');
    const station = await open('Station');
    const history = await open('History');
    const display = await open('Display');
    function locate(doc, text) {
        const i = doc.getText().indexOf(text);
        assert.notEqual(i, -1, text);
        return doc.positionAt(i);
    }
    async function targets(doc, text) {
        const position = locate(doc, text).translate(0, 1);
        const result = await cmd('vscode.executeDefinitionProvider', doc.uri, position);
        return result.map(d => (d.uri ?? d.targetUri).toString());
    }
    const helper = async () => (await targets(station, 'LastOr<Reading>')).includes(history.uri.toString());
    async function replace(doc, before, after) {
        const editor = await show(doc);
        const start = locate(doc, before);
        const range = new api.Range(start, start.translate(0, before.length));
        assert(await editor.edit(e => e.replace(range, after)));
    }
    const bind = (docs, modules = []) => cmd('monadsharp.bindGiveLibrary', {
        sources:docs.map(d => d.uri), modules, recordEntries:[]
    });
    const run = async n => {
        await show(display);
        return cmd('monadsharp.runGivePackage', {entry, input:JSON.stringify([String(n)])});
    };
    async function expect(n, expected) {
        const result = JSON.parse(await run(n));
        assert.equal(result.failure, null);
        assert.equal(result.value, String(expected));
    }
    const source = await bind([station, history, series, display]);
    assert.equal(source.documents, 4);
    assert(source.valid);
    assert(await helper());
    assert((await targets(history, 'values)')).includes(series.uri.toString()));
    await expect(-1, 42);
    await replace(history, 'samples.values', 'samples.absent');
    await until('rejected array projection', () => api.languages.getDiagnostics(history.uri)
        .some(d => d.severity === api.DiagnosticSeverity.Error));
    assert(!await helper());
    assert.equal(await run(-1), undefined);
    await replace(history, 'samples.absent', 'samples.values');
    await until('restored cross-file helper', helper);
    await replace(station, 'Reading(15, 42)', 'Reading(15, 43)');
    await until('rechecked unsaved reading', helper);
    assert(station.isDirty);
    await expect(-1, 43);
    assert((await fs.readFile(station.fileName, 'utf8')).includes('Reading(15, 42)'));
    await replace(station, 'Reading(15, 43)', 'Reading(15, 42)');
    for (const doc of [station, history]) assert(await doc.save());
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents, 0);

    async function pack(name, sha256, docs, imports = []) {
        const args = ['pack', ...imports.flatMap(p => ['--module', p.uri.fsPath, p.sha256]),
            name, ...docs.map(doc => doc.fileName)];
        const {stdout} = await execFile(path.join(root, 'give'), args, {cwd:root, encoding:'buffer'});
        assert.equal(createHash('sha256').update(stdout).digest('hex'), sha256);
        const file = path.join(dir, name + '.module.json');
        await fs.writeFile(file, stdout);
        return {uri:api.Uri.file(file), sha256};
    }
    const base = await pack('Collections', 'd1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335', [series]);
    const readings = await pack('Readings', 'ed42674457e3ef7e8df61017e556816106346375f449c6ebcff582bf4d3f454c',
        [station, history], [base]);
    for (const pins of [[readings, base], [base, readings]]) {
        const reply = await bind([display], pins);
        assert.equal(reply.documents, 1);
        assert(reply.valid);
        const links = await targets(display, 'Latest(incoming)');
        assert.equal(links.length, 1);
        const target = api.Uri.parse(links[0]);
        assert.equal(target.scheme, 'give-module');
        assert.equal(target.path.split('/')[1], readings.sha256);
        const view = await api.workspace.openTextDocument(target);
        assert.equal(view.getText(), station.getText());
        await expect(0, 0);
    }
    // Reject a partial dependency closure and preserve the previous valid selection.
    assert.equal(await bind([display], [readings]), undefined);
    await expect(-1, 42);
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents, 0);
};
