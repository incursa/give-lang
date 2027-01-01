// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');

module.exports = async function checkApplication(api, until) {
    const dir = path.join(path.dirname(process.env.GIVE_PREVIEW_APP),'reminders');
    const cmd = (name,...args) => api.commands.executeCommand(name,...args);
    const files = {};
    for (const relative of [
        'examples/reminders/Schedule.gv', 'examples/reminders/ReadDelay.gv', 'examples/reminders/ReadDelay.gv.json',
        'Experiments/TypesBcl/Calendar.gv', 'Experiments/TypesBcl/Calendar.gv.json',
        'examples/periods/Instants.gv', 'examples/periods/Periods.gv', 'examples/reminders/Parts.json'
    ]) {
        const copy = path.join(dir,relative);
        await fs.mkdir(path.dirname(copy), {recursive:true});
        await fs.copyFile(path.resolve(__dirname,'../../..',relative),copy);
        if (!relative.endsWith('.gv.json')) files[path.parse(relative).name] = copy;
    }
    const docs = {};
    for (const [key, file] of Object.entries(files)) {
        const doc = docs[key] = await api.workspace.openTextDocument(api.Uri.file(file));
        await api.window.showTextDocument(doc, {preview:false});
    }
    const {Parts, ReadDelay, Schedule, Calendar} = docs;
    const sources = Object.values(docs).filter(d => d !== Parts).map(d => d.uri);
    const bind = () => cmd('monadsharp.bindGiveApplication', {manifest:Parts.uri,sources});
    const result = await bind();
    assert.equal(result?.valid,true,JSON.stringify(result));
    assert.equal(result.entries,2);
    const position = (doc, name) => {
        const i = doc.getText().indexOf(name);
        assert.notEqual(i,-1,name);
        return doc.positionAt(i);
    };
    const target = async (doc, name, other) => {
        const found = await cmd('vscode.executeDefinitionProvider',doc.uri,position(doc,name).translate(0,1));
        return found.some(d => (d.uri ?? d.targetUri).toString() === other.uri.toString());
    };
    assert(await target(Schedule,'ReadDelay(raw)',ReadDelay));
    assert(await target(Schedule,'supplied &&',ReadDelay));
    assert(await target(ReadDelay,'TryParseFixed(input)',Calendar));
    // Re-selecting an incomplete set must leave the original application intact.
    const incomplete = await cmd('monadsharp.bindGiveApplication', {
        manifest:Parts.uri, sources:sources.filter(uri => uri.toString() !== Calendar.uri.toString())
    });
    assert.equal(incomplete, undefined);
    assert(await target(Schedule,'ReadDelay(raw)',ReadDelay));
    assert(await target(ReadDelay,'TryParseFixed(input)',Calendar));
    const bcl = await api.window.showTextDocument(Calendar);
    const point = position(Calendar,'tail, DurationScan(');
    assert(await bcl.edit(e => e.replace(new api.Range(point,point.translate(0,4)),'false')));
    await until('BCL fault in composed service', () => api.languages.getDiagnostics(Calendar.uri)
        .some(d => d.code === 'MS5108' && d.range.contains(point)));
    assert(!(await target(Schedule,'ReadDelay(raw)',ReadDelay)));
    assert(await bcl.edit(e => e.replace(new api.Range(point,point.translate(0,5)),'tail')));
    await until('BCL repair before save', async () =>
        !api.languages.getDiagnostics(Calendar.uri).length && await target(Schedule,'ReadDelay(raw)',ReadDelay));
    assert.equal(Calendar.getText(),await fs.readFile(Calendar.fileName,'utf8'));
    assert(await Calendar.save());
    const manifest = await api.window.showTextDocument(Parts);
    assert(await manifest.edit(e => e.insert(Parts.positionAt(0),' ')));
    await until('manifest edit detaches application', async () => !(await target(Schedule,'ReadDelay(raw)',ReadDelay)));
    assert(await manifest.edit(e => e.delete(new api.Range(Parts.positionAt(0),Parts.positionAt(1)))));
    assert.equal(Parts.getText(),await fs.readFile(Parts.fileName,'utf8'));
    assert(await Parts.save());
    assert(!Parts.isDirty);
    assert.deepEqual(await bind(),result);
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents,0);
};
