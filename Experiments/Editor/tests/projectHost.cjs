// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

// Use the real editor, language server, checkout launcher and Output channel.
// Supply only the save destination instead of automating a native file picker.
module.exports = async function projectHost(api, until) {
    const root = path.resolve(__dirname,'../../..');
    const dir = await fs.mkdtemp(path.join(root,'tmp/project-host.'));
    const uri = name=>api.Uri.file(path.join(dir,name));
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const documents = new Set();
    const show = async doc=>{
        documents.add(doc);
        return api.window.showTextDocument(doc,{preview:false,viewColumn:api.ViewColumn.One});
    };
    const save = name=>cmd('monadsharp.createProject',{destination:uri(name)});
    const errors = doc=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    const lenses = doc=>cmd('vscode.executeCodeLensProvider',doc.uri);
    const hasCreate = async doc=>(await lenses(doc)).some(l=>l.command?.command==='monadsharp.createProject');
    const output = match=>api.workspace.textDocuments.some(d=>d.uri.scheme==='output' && match.test(d.getText()));
    const read = name=>fs.readFile(uri(name).fsPath,'utf8');
    const incident = 'int main(){ Console.WriteLine("Hello!"); }';
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        const empty = await api.workspace.openTextDocument({language:'monadsharp',content:''});
        await show(empty);
        const suggestions = await cmd('vscode.executeCompletionItemProvider',empty.uri,empty.positionAt(0));
        assert(suggestions.items.some(i=>i.label==='console' && i.insertText instanceof api.SnippetString));
        assert.equal(empty.getText(),'');
        const draft = await api.workspace.openTextDocument({language:'monadsharp',content:incident});
        await show(draft);
        assert(draft.isUntitled);
        await until(()=>errors(draft).length);
        assert(await hasCreate(draft));
        assert.equal(await cmd('monadsharp.run',draft.uri),undefined);
        assert.equal(await cmd('monadsharp.runGive',draft.uri),undefined);
        assert.equal(draft.getText(),incident);
        assert.deepEqual(await fs.readdir(dir),[]);
        const range = new api.Range(draft.positionAt(0),draft.positionAt(incident.length));
        const actions = await cmd('vscode.executeCodeActionProvider',draft.uri,range,'quickfix');
        const fix = actions.find(a=>a.title==='Complete Give console program');
        assert(fix?.edit,JSON.stringify(actions.map(a=>a.title)));
        assert(await api.workspace.applyEdit(fix.edit));
        await until(()=>!errors(draft).length);
        const fixed = draft.getText();
        assert.match(fixed,/import Give\.Console;/);
        assert.match(fixed,/return 0;/);
        assert(fixed.includes('Console.WriteLine("Hello!");'));
        const version = draft.version;
        await fs.writeFile(uri('Taken.gv.json').fsPath,'keep');
        assert.equal(await save('Taken.gv'),undefined);
        assert.equal(await read('Taken.gv.json'),'keep');
        await assert.rejects(read('Taken.gv'),{code:'ENOENT'});
        assert.equal(await save('Greeting.gv'),true);
        const project = api.window.activeTextEditor.document;
        documents.add(project);
        assert.equal(project.fileName,uri('Greeting.gv').fsPath);
        assert(!draft.isClosed && draft.isDirty && draft.version===version);
        assert.equal(draft.getText(),fixed);
        assert.equal(await read('Greeting.gv'),fixed);
        assert.deepEqual(JSON.parse(await read('Greeting.gv.json')),{schema:'give.project.v3',source:'Greeting.gv'});
        await until(async()=>!errors(project).length && !await hasCreate(project));
        assert(!output(/Greeting\.gv · Starting give run/));
        const runs = await Promise.all([cmd('monadsharp.runGive',project.uri),cmd('monadsharp.runGive',project.uri)]);
        assert.deepEqual(runs.filter(r=>r!==undefined),['Hello!\n']);
        await until(()=>output(/Starting give run[\s\S]*Hello!\r?\nProcess exited with status 0/));

        // Loose files stay drafts until explicit creation. A dirty copy
        // remains dirty in its original tab, including after a failed save.
        await fs.writeFile(uri('Loose.gv').fsPath,incident);
        const loose = await api.workspace.openTextDocument(uri('Loose.gv'));
        const editor = await show(loose);
        await until(()=>errors(loose).length);
        assert(await hasCreate(loose));
        assert.equal(await cmd('monadsharp.run',loose.uri),undefined);
        await assert.rejects(read('Loose.gv.json'),{code:'ENOENT'});
        const edited = fixed.replace('return 0;', 'return 7;');
        assert(await editor.edit(e=>e.replace(new api.Range(loose.positionAt(0),loose.positionAt(incident.length)),edited)));
        await until(()=>!errors(loose).length);
        assert.equal(await save('Greeting.gv'),undefined);
        assert.equal(await read('Greeting.gv'),fixed);
        assert.equal(await save('Separate.gv'),true);
        const separate = api.window.activeTextEditor.document;
        documents.add(separate);
        assert.equal(await read('Separate.gv'),edited);
        assert(loose.isDirty && !loose.isClosed && loose.getText()===edited);
        assert.equal(await read('Loose.gv'),incident);
        await assert.rejects(read('Loose.gv.json'),{code:'ENOENT'});
        assert.equal(await cmd('monadsharp.runGive',separate.uri),'Hello!\n');
        await until(()=>output(/Hello!\r?\nProcess exited with status 7/));

        await fs.writeFile(uri('Plain.give').fsPath,fixed);
        const plain = await api.workspace.openTextDocument(uri('Plain.give'));
        await show(plain);
        assert(await hasCreate(plain));
        assert.equal(await cmd('monadsharp.createProject',plain.uri),true);
        assert.deepEqual(JSON.parse(await read('Plain.give.json')),{schema:'give.project.v3',source:'Plain.give'});
        const legacy = await api.workspace.openTextDocument({language:'monadsharp',content:'int main(){var n=42; return n;}'});
        await show(legacy);
        assert(await hasCreate(legacy));
        await cmd('monadsharp.selectProfile','integer');
        assert(!await hasCreate(legacy));
        assert.equal((await cmd('monadsharp.run')).reference.values.result,42);
        await cmd('monadsharp.selectProfile','auto');
        assert(await hasCreate(legacy));
        console.log('PASS Give untitled, loose files, diagnostic repair, preserved drafts, collisions, explicit Run and exit');
    } finally {
        for (const doc of documents) if (!doc.isClosed) {
            await show(doc);
            await cmd('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
