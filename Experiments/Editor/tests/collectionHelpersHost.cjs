// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const {source} = require('./collectionHelpers.cjs');

module.exports = async function collectionHelpersHost(api, until) {
    const dir = await fs.mkdtemp(path.resolve(__dirname,'../../../tmp/collection-host.'));
    const file = path.join(dir,'Tray.gv');
    const command = (name,...args) => api.commands.executeCommand(name,...args);
    let doc;
    function at(token) {
        const start = doc.getText().indexOf(token);
        assert(start >= 0,token);
        return doc.positionAt(start);
    }
    const diagnostics = () => api.languages.getDiagnostics(doc.uri);
    async function hover(token) {
        const items = await command('vscode.executeHoverProvider',doc.uri,at(token));
        return items.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n')
            .replaceAll('&nbsp;',' ').replaceAll('&lt;','<').replaceAll('&gt;','>').replaceAll('\\','');
    }
    async function targets(token) {
        return command('vscode.executeDefinitionProvider',doc.uri,at(token));
    }
    async function definition(from,to) {
        assert((await targets(from)).some(d=>(d.uri ?? d.targetUri).toString() === doc.uri.toString() &&
            (d.range ?? d.targetSelectionRange).start.isEqual(at(to))),from);
    }
    async function edit(text) {
        const editor = await api.window.showTextDocument(doc);
        const all = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(e=>e.replace(all,text)));
    }
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        await fs.writeFile(file,source);
        await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Tray.gv'}));
        doc = await api.workspace.openTextDocument(api.Uri.file(file));
        await api.window.showTextDocument(doc,{preview:false});
        await until(async()=>/With<Rate>.*closed/.test(await hover('With<Rate>')));
        assert.deepEqual(diagnostics(),[]);
        assert.match(await hover('Tray< /*'),/Tray<T>.*open/);
        assert.match(await hover('With<Rate>'),/Tray<Rate> With<Rate>\(Tray<Rate> items, int i, Rate value\)/);
        assert.match(await hover('low +'),/int Tray<int>\.low/);
        assert.match(await hover('Saved)).cents'),/9 .*const int Saved/);
        await definition('T> With','T>(Tray<T>');
        await definition('T> items','T>(Tray<T>');
        await definition('low +','low; E');
        await definition('With<Rate>','With<T>');
        const completions = await command('vscode.executeCompletionItemProvider',doc.uri,at('low }'));
        assert(completions.items.some(item=>item.label === 'high' && item.detail?.includes('Tray<A>')));
        await edit(source.replace('items.low','items.absent'));
        const problem = await until(()=>diagnostics().find(d=>d.code === 'GV2082'));
        assert(problem.range.start.isEqual(at('absent')));
        assert.match(await hover('With<Rate>'),/unverified/);
        assert.doesNotMatch(await hover('low +'),/Tray<int>/);
        assert.deepEqual(await targets('low +'),[]);
        await edit('// moved\n'+source.replace('1, 9','1, 8'));
        await until(async()=>!diagnostics().length && /8 .*const int Saved/.test(await hover('Saved)).cents')));
        await definition('low +','low; E');
        assert(doc.isDirty);
        assert.equal(await fs.readFile(file,'utf8'),source);
        console.log('PASS desktop open and closed collection helpers, selectors, invalidation and unsaved repair');
    } finally {
        if (doc && !doc.isClosed) {
            await api.window.showTextDocument(doc);
            await command('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
