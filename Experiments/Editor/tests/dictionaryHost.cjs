// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const execFile = require('node:util').promisify(require('node:child_process').execFile);
const {createHash} = require('node:crypto');

const root = path.resolve(__dirname,'../../..');
const linear = `namespace Live;
import Collections;
public int Read(char key){
    var table=Add<char,int>(Empty<char,int>(),'A',7);
    return GetOr<char,int>(table,key,-1);
}`;
const frozen = `namespace Cold;
import FrozenCollections;
private const FrozenDictionary<char,int> Saved =
    Freeze<char,int>(AddFrozen<char,int>(StartFrozen<char,int>(),'A',11));
public int Read(char key){return FrozenGetOr<char,int>(Saved,key,-1);}`;

// Bind one editable source library and one sealed module in the same session.
// All changes, including the stale pin control, target disposable copies.
module.exports = async function dictionaryHost(api,until) {
    const dir = await fs.mkdtemp(path.join(root,'tmp/dictionary-host.'));
    const docs = [];
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const show = doc=>api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    async function open(name,text) {
        const file = path.join(dir,name);
        await fs.writeFile(file,text);
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
        return doc;
    }
    function at(doc,token) {
        const start = doc.getText().indexOf(token);
        assert(start>=0,token);
        return doc.positionAt(start);
    }
    const definitions = (doc,token)=>cmd('vscode.executeDefinitionProvider',doc.uri,at(doc,token).translate(0,1));
    async function resolves(doc,token,owner,decl) {
        return (await definitions(doc,token)).some(d=>
            (d.uri ?? d.targetUri).toString()===owner.uri.toString() &&
            (d.range ?? d.targetSelectionRange).start.isEqual(at(owner,decl)));
    }
    async function edit(doc,text) {
        const editor = await show(doc);
        const whole = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(e=>e.replace(whole,text)));
    }
    const errors = doc=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    async function run(doc,entry,key) {
        await show(doc);
        return cmd('monadsharp.runGivePackage',{entry,input:JSON.stringify([key])});
    }
    async function value(doc,entry,key,expected) {
        const raw = await run(doc,entry,key);
        assert(raw,entry);
        const response = JSON.parse(raw);
        assert.equal(response.failure,null);
        assert.equal(response.value,expected);
        assert.deepEqual(response.calls,[]);
    }
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        const library = path.join(root,'examples/collections');
        const source = await fs.readFile(path.join(library,'Dictionary.gv'),'utf8');
        const moduleText = await fs.readFile(path.join(library,'FrozenDictionary.gv'),'utf8');
        const {stdout:bytes} = await execFile('dotnet',[path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll'),
            'pack','FrozenCollections','FrozenDictionary.gv'],{cwd:library,encoding:'buffer'});
        assert.equal(JSON.parse(bytes).schema,'give.module.v15');
        const sha256 = createHash('sha256').update(bytes).digest('hex');
        const file = path.join(dir,'module.json');
        await fs.writeFile(file,bytes);
        const lib = await open('Dictionary.gv',source);
        const live = await open('Live.gv',linear);
        const cold = await open('Cold.gv',frozen);
        const bound = await cmd('monadsharp.bindGiveLibrary',{sources:docs.map(d=>d.uri),
            modules:[{uri:api.Uri.file(file),sha256}],recordEntries:[]});
        assert.deepEqual(bound,{documents:3,entries:2,valid:true});
        const view = await api.workspace.openTextDocument(api.Uri.parse('give-module:/'+sha256+'/0.gv.txt'));
        assert.equal(view.getText(),moduleText);
        const ready = async ()=>docs.every(doc=>!errors(doc).length) &&
            await resolves(live,'GetOr<char',lib,'GetOr<K, V>') &&
            await resolves(cold,'FrozenGetOr<char',view,'FrozenGetOr<K, V>');
        await until(ready);
        await value(live,'Live.Read','A','7');
        await value(cold,'Cold.Read','A','11');

        await edit(live,linear.replace('-1','Count(table.keys)'));
        await until(()=>errors(live).some(d=>d.code==='GV2090' || d.message.includes('GV2090')));
        assert.deepEqual(await definitions(live,'keys)'),[]);
        assert.deepEqual(await definitions(cold,'FrozenGetOr<char'),[]);
        assert.equal(await run(cold,'Cold.Read','A'),undefined);
        await edit(live,linear.replace("'A',7","'A',9"));
        await until(ready);
        await value(live,'Live.Read','A','9');
        assert(live.isDirty);
        assert.equal(await fs.readFile(live.fileName,'utf8'),linear);

        await edit(cold,frozen.replace('-1','Count(Saved.offsets)'));
        await until(()=>errors(cold).some(d=>d.code==='GV2090' || d.message.includes('GV2090')));
        assert.deepEqual(await definitions(cold,'offsets)'),[]);
        await edit(cold,frozen.replace("'A',11","'A',13"));
        await until(ready);
        await value(cold,'Cold.Read','A','13');
        assert(cold.isDirty);
        assert.equal(await fs.readFile(cold.fileName,'utf8'),frozen);
        await fs.appendFile(file,' ');
        assert.equal(await run(cold,'Cold.Read','A'),undefined);
        console.log('PASS desktop dictionary source and pinned navigation, privacy, stale Run refusal and unsaved repair');
    } finally {
        try {
            await cmd('monadsharp.detachGivePackage');
            for (const doc of docs.reverse()) if (!doc.isClosed) {
                await show(doc);
                await cmd('workbench.action.revertAndCloseActiveEditor');
            }
        } finally { await fs.rm(dir,{recursive:true,force:true}); }
    }
};
