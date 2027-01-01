// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

// Exercise the registered commands and actual language providers in the
// disposable extension host. Only copies under checkout/tmp are edited.
module.exports = async function frozenHost(api, until) {
    const root = path.resolve(__dirname, '../../..');
    const input = await fs.readFile(path.join(root,'examples/tables/Lookup.gv'),'utf8');
    const dir = await fs.mkdtemp(path.join(root,'tmp/lookup-host.'));
    const command = (method,...args) => api.commands.executeCommand(method,...args);
    const show = doc => api.window.showTextDocument(doc,{preview:false});
    const docs = [];
    async function open(name, text) {
        const file = path.join(dir,name);
        await fs.writeFile(file,text,{flag:'wx'});
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
        return doc;
    }
    async function replace(doc,text) {
        const editor = await show(doc);
        const version = doc.version;
        const range = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(e=>e.replace(range,text)));
        assert(doc.version>version);
    }
    function at(doc,token) {
        const start = doc.getText().indexOf(token);
        assert.notEqual(start,-1,token);
        return doc.positionAt(start);
    }
    const diagnostics = doc => api.languages.getDiagnostics(doc.uri);
    const issue = (doc,code) => until(()=>diagnostics(doc).find(d=>d.code===code));
    async function hover(doc,token) {
        const results = await command('vscode.executeHoverProvider',doc.uri,at(doc,token));
        return results.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n').replaceAll('&nbsp;', ' ');
    }
    async function definition(doc,use,decl) {
        const targets = await command('vscode.executeDefinitionProvider',doc.uri,at(doc,use));
        assert(targets.some(d=>(d.uri ?? d.targetUri).toString()===doc.uri.toString() &&
            (d.range ?? d.targetSelectionRange).start.isEqual(at(doc,decl))),use);
    }
    async function check(doc,tables) {
        await show(doc);
        const version = doc.version;
        const result = await command('monadsharp.checkFrozen');
        assert.deepEqual(result,{uri:doc.uri.toString(),version,valid:tables>0,tables});
        if (tables) await until(()=>!diagnostics(doc).length);
    }
    async function unverified(doc) {
        const description = await hover(doc,'Codes =');
        assert.match(description,/const FrozenBytes Codes/);
        assert.doesNotMatch(description,/frozen bytes?/);
    }

    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        assert((await api.commands.getCommands()).includes('monadsharp.checkFrozen'));
        const doc = await open('Lookup.gv',input);
        assert.equal(doc.languageId,'monadsharp');
        await issue(doc,'GVFROZENCHECK');
        await unverified(doc);
        await check(doc,1);
        assert.match(await hover(doc,'Codes[offset]'),/4194304 frozen bytes/);
        await definition(doc,'Codes[offset]','Codes =');

        const aliases = input.replace('64, Page','2, ((Page))')
            .replace('private bytes Page','private const FrozenBytes Twin = FreezePages(2, Page);\nprivate bytes Page')
            .replace('return Codes[offset];','var alias = Codes; return alias[offset] + Twin[offset];');
        await replace(doc,aliases);
        await issue(doc,'GVFROZENCHECK');
        await unverified(doc);
        await check(doc,2);
        for (const token of ['Codes;', 'Twin[offset]'])
            assert.match(await hover(doc,token),/131072 frozen bytes/);
        assert.match(await hover(doc,'alias[offset]'),/bytes alias/);
        await definition(doc,'alias[offset]','alias =');
        await definition(doc,'Page))','Page(int');
        await definition(doc,'Twin[offset]','Twin =');

        await replace(doc,aliases.replace('Byte(page)','Byte(page + 255)'));
        await issue(doc,'GVFROZENCHECK');
        await check(doc,0);
        assert.match((await issue(doc,'GV2015')).message,/Overflow/);
        await unverified(doc);
        assert.doesNotMatch(await hover(doc,'Twin[offset]'),/frozen bytes/);
        await replace(doc,aliases.replace('var data = Byte(page);','var read = Codes; var data = Byte(read[page]);'));
        await check(doc,0);
        assert.match((await issue(doc,'GV2081')).message,/cannot be read/);
        await unverified(doc);
        await replace(doc,input.replace('64, Page','1, Page'));
        await check(doc,1);
        assert.match(await hover(doc,'Codes[offset]'),/65536 frozen bytes/);
        assert(doc.isDirty);
        assert.equal(await fs.readFile(doc.fileName,'utf8'),input);

        // The refusal must be the frozen-reader preflight on a saved, valid
        // project, not a missing manifest, dirty buffer or unavailable command.
        const manifest = JSON.stringify({schema:'give.project.v3',source:'Attached.gv'});
        const header = await open('Attached.gv.json',manifest);
        const attached = await open('Attached.gv',input.replace('64, Page','2, Page'));
        await issue(attached,'GVFROZENCHECK');
        await replace(header,manifest.replace('Attached.gv','Wrong.gv'));
        await issue(attached,'GVEDITOR');
        await check(attached,0);
        await unverified(attached);
        await show(header);
        await command('workbench.action.revertAndCloseActiveEditor');
        await issue(attached,'GVFROZENCHECK');
        await check(attached,1);
        assert(!attached.isDirty);
        assert.match(await hover(attached,'Codes[offset]'),/131072 frozen bytes/);
        const starts = [];
        const tracker = api.debug.onDidStartDebugSession(s=>starts.push(s.type));
        try {
            // host.sh also checks both diagnostics logged by the extension in test mode.
            for (const name of ['runGive','replayGive']) {
                assert.equal(await command('monadsharp.'+name,{input:'1'}),undefined);
                assert.equal(api.window.activeTextEditor.document,attached);
            }
        } finally {
            tracker.dispose();
        }
        assert(!starts.includes('give-replay'));
        assert.deepEqual((await fs.readdir(dir)).sort(),['Attached.gv','Attached.gv.json','Lookup.gv']);
        console.log('PASS desktop frozen Lookup, checked sizes, aliases, invalidation, faults, project edits and Run/Replay refusal');
    } finally {
        for (const doc of docs.reverse()) if (!doc.isClosed) {
            await show(doc);
            await command('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
