// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
// This runs in the trusted *disposable* profile of packaged.py. Only VS Code
// requests tokens. Observe the client log so a manual full request cannot
// conceal an editor that keeps old highlights on an unchanged sibling.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {createHash} = require('node:crypto');
const {execFileSync} = require('node:child_process');

async function changes(logs,uri) {
    const results = [];
    for (const file of await fs.readdir(logs,{recursive:true})) {
        if (!file.endsWith('-MonadSharp.log')) continue;
        const ids = new Set();
        const lines = (await fs.readFile(path.join(logs,file),'utf8')).split('\n');
        lines.pop(); // Leave a partially flushed message to the next poll.
        for (const line of lines) {
            if (!line.startsWith('[LSP') || !line.includes('"isLSPMessage"')) continue;
            const {type,message} = JSON.parse(line.slice(line.indexOf('{')));
            if (type === 'send-request' && message.method === 'textDocument/semanticTokens/full' &&
                message.params.textDocument.uri === uri) ids.add(message.id);
            if (type === 'receive-response' && ids.delete(message.id) && message.result)
                results.push(message.result.data);
        }
    }
    return results;
}

module.exports = async function temperatureHost(api,until,root,extension) {
    const logs = path.join(process.env.GIVE_BOX,'profile/logs');
    const dir = await fs.mkdtemp(path.join(root,'tmp/temperature '));
    const sample = path.resolve(__dirname,'../../../examples/learn/Temperature');
    const source = path.join(dir,'ThermalUnits.gv');
    const open = async name => {
        const file = path.join(dir,name);
        for (const suffix of ['', '.json']) await fs.copyFile(path.join(sample,name)+suffix,file+suffix);
        return api.workspace.openTextDocument(api.Uri.file(file));
    };
    const library = await open('ThermalUnits.gv');
    const reading = await open('Reading.gv');
    const version = reading.version;
    const bytes = execFileSync('dotnet',
        [path.join(extension,'server/tools/Monad.Library.dll'),'pack','ThermalUnits',source]);
    // The selected module can be outside the open workspace.
    const pin = {uri:api.Uri.file(path.join(process.env.GIVE_BOX,'units.json')),
        sha256:createHash('sha256').update(bytes).digest('hex')};
    await fs.writeFile(pin.uri.fsPath,bytes,{flag:'wx'});
    const cmd = (name,...args) => api.commands.executeCommand(name,...args);
    const bind = async sealed => {
        const reply = await cmd('monadsharp.bindGiveLibrary',{
            sources:sealed ? [reading.uri] : [library.uri,reading.uri],
            modules:sealed ? [pin] : [],recordEntries:[]
        });
        assert.equal(reply?.valid,true);
    };
    await api.window.showTextDocument(reading,{preview:false,viewColumn:api.ViewColumn.Two});
    const editor = await api.window.showTextDocument(library,{preview:false,viewColumn:api.ViewColumn.One});
    const edit = async (before,after) => {
        const i = library.getText().indexOf(before);
        assert(i >= 0);
        const range = new api.Range(library.positionAt(i),library.positionAt(i+before.length));
        assert(await editor.edit(e => e.replace(range,after)));
    };
    // main and its parameter, imported function and constructor, local argument.
    const expected = [3,11,4,3,2, 0,9,13,2,2, 1,11,23,3,0, 0,24,20,4,0, 0,21,13,2,0];
    const trace = () => changes(logs,reading.uri.toString());
    async function expect(label,action,data) {
        const start = (await trace()).length;
        await action();
        await until(label,async () => {
            const rows = await trace();
            if (rows.length <= start || rows.at(-1).length !== data.length) return false;
            assert.deepEqual(rows.at(-1),data,label);
            return true;
        });
        assert.equal(reading.version,version);
        assert(api.window.visibleTextEditors.some(e=>e.document===reading));
    }
    await expect('bound caller',()=>bind(false),expected);
    await expect('invalid sibling',()=>edit('reading.amount','reading.missing'),[]);
    await expect('repaired sibling',()=>edit('reading.missing','reading.amount'),expected);
    assert(await library.save());
    await expect('pinned caller',()=>bind(true),expected);
    const call = reading.positionAt(reading.getText().indexOf('ReadingFahrenheitTenths')+1);
    const locations = async () => (await cmd('vscode.executeDefinitionProvider',reading.uri,call))
        .map(site => (site.uri ?? site.targetUri).toString());
    assert.deepEqual(await locations(),['give-module:/'+pin.sha256+'/0.gv.txt']);
    await expect('changed external pin',()=>fs.appendFile(pin.uri.fsPath,' '),[]);
    assert.deepEqual(await locations(),[]);
    await fs.writeFile(pin.uri.fsPath,bytes);
    await expect('explicit rebind',()=>bind(true),expected);
    await expect('detach',()=>cmd('monadsharp.detachGivePackage'),[]);

    // This exercise alone needs two groups. In a background window VS Code
    // can keep reporting the reader in group two as active after a later
    // test shows another document in group one. Close only our saved tabs.
    const ours=new Set([library.uri.toString(),reading.uri.toString()]);
    const tabs=()=>api.window.tabGroups.all.flatMap(g=>g.tabs)
        .filter(t=>ours.has(t.input?.uri?.toString()));
    const done=tabs();
    assert.equal(done.length,2);
    assert(done.every(t=>!t.isDirty));
    assert(await api.window.tabGroups.close(done));
    await until('temperature exercise tabs closed',()=>tabs().length===0);
};
