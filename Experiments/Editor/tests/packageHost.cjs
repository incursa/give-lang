// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const {fixture,entry,alphabet} = require('./packageRun.cjs');

module.exports = async function packageHost(api,until) {
    const dir = path.join(path.dirname(process.env.GIVE_PREVIEW_APP),'fastid');
    const {sources,modules} = await fixture(dir);
    const cmd = (name,...args) => api.commands.executeCommand(name,...args);
    const show = doc => api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    const docs = [];
    for (const file of sources) {
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
    }
    const [codec,parse,consumer] = docs;
    const pins = modules.map(m => ({uri:api.Uri.file(m.file),sha256:m.sha256}));
    const bind = modules => cmd('monadsharp.bindGiveLibrary',{sources:docs.map(d=>d.uri),modules,recordEntries:[entry]});
    assert.deepEqual(await bind(pins),{documents:3,entries:1,valid:true});
    function position(doc, text) {
        const start = doc.getText().indexOf(text);
        assert.notEqual(start,-1,text);
        return doc.positionAt(start);
    }
    async function definitions(doc, text) {
        return (await cmd('vscode.executeDefinitionProvider',doc.uri,position(doc,text).translate(0,1)))
            .map(d => (d.uri ?? d.targetUri).toString());
    }
    const crossFile = async () => (await definitions(consumer,'Alphabet')).includes(codec.uri.toString());
    assert(await crossFile());
    const pinned = 'give-module:/' + pins[0].sha256 + '/0.gv.txt';
    assert((await definitions(parse,'TryParseInt64')).includes(pinned));
    const view = await api.workspace.openTextDocument(api.Uri.parse(pinned));
    assert.equal(view.getText(),await fs.readFile(path.join(dir,'Integers.gv'),'utf8'));
    const run = () => cmd('monadsharp.runGivePackage',{entry,input:'["80"]'});
    const result = async encoded => {
        const response = JSON.parse(await run());
        assert.equal(response.failure,null);
        assert.deepEqual(response.value,{type:'ParsedId',fields:{ok:true,value:'80',encoded}});
    };
    await result(alphabet);
    const editor = await show(codec);
    const start = position(codec,alphabet);
    const change = async (before,after) => {
        assert(await editor.edit(e => e.replace(new api.Range(start,start.translate(0,before.length)),after)));
    };
    await change(alphabet,'"' + alphabet);
    await until('bad library edit',()=>api.languages.getDiagnostics(codec.uri).some(d=>d.severity===0));
    assert(!await crossFile());
    assert.equal(await run(),undefined);
    await change('"' + alphabet,'x' + alphabet);
    await until('unsaved package repair',async()=> !api.languages.getDiagnostics(codec.uri).length && await crossFile());
    assert(codec.isDirty);
    await result('x' + alphabet);
    assert(!(await fs.readFile(codec.fileName,'utf8')).includes('x' + alphabet));
    await change('x' + alphabet,alphabet);
    assert(await codec.save());
    // A failed pin selection must leave the prior binding intact. An exact
    // file replacement cannot silently supply a different module for Run.
    assert.equal(await bind([{...pins[0],sha256:pins[1].sha256}]),undefined);
    assert(await crossFile());
    const file = modules[0].file;
    const saved = await fs.readFile(file);
    await fs.appendFile(file,' ');
    assert.equal(await run(),undefined);
    await fs.writeFile(file,saved);
    assert.equal((await bind(pins)).valid,true);
    await result(alphabet);
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents,0);
};
