// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');

module.exports = async function divisionHost(api,until) {
    const dir = await fs.mkdtemp(path.resolve(__dirname,'../../../tmp/division-host.'));
    const file = path.join(dir,'Check.gv');
    const main = expr=>'int main(int n) { return '+expr+'; }';
    const original = main('7 / n');
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    let doc;
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        await fs.writeFile(file,original);
        await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Check.gv'}));
        doc = await api.workspace.openTextDocument(api.Uri.file(file));
        const show = ()=>api.window.showTextDocument(doc,{preview:false});
        await show();
        async function hover(token) {
            const offset=doc.getText().indexOf(token);
            assert(offset>=0,token);
            const items = await cmd('vscode.executeHoverProvider',doc.uri,doc.positionAt(offset));
            return items.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n').replaceAll('&nbsp;',' ');
        }
        async function edit(body) {
            const editor = await show();
            assert(await editor.edit(e=>e.replace(new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length)),main(body))));
            assert.doesNotMatch(await hover('/'),/Advice for checked main/);
        }
        async function explain() {
            await show();
            const version = doc.version;
            const result = await cmd('monadsharp.explainDivisionSafety');
            assert.equal(result?.version,version);
            assert.equal(doc.version,version);
            assert.deepEqual(api.languages.getDiagnostics(doc.uri),[]);
            return result;
        }
        await until(async()=>/Give.*literal/.test(await hover('7')));
        assert.doesNotMatch(await hover('/'),/checked first failure/);
        const [first] = (await explain()).sites;
        assert.deepEqual(first.zero.inputs,[0]);
        assert.equal(first.overflow.verdict,'Proved');
        assert.match(await hover('/'),/checked first failure/);
        assert(!doc.isDirty);
        await edit('if(n == n) { 0 } else { 7 / n }');
        await explain();
        assert.match(await hover('/'),/Undemanded/);
        await edit('7 / (n*n)');
        assert((await explain()).unknownReason);
        assert.doesNotMatch(await hover('/'),/ruled out|checked first failure/);
        await edit('9 / n + n / 0');
        const [left,right] = (await explain()).sites;
        assert.deepEqual(left.zero.inputs,[0]);
        assert.notEqual(right.zero.inputs[0],0);
        assert.match(await hover('n / 0'),/checked first failure/);
        assert.equal(await fs.readFile(file,'utf8'),original);
        console.log('PASS desktop division advice, demand, unknown, distinct first failures and invalidation');
    } finally {
        if (doc && !doc.isClosed) {
            await api.window.showTextDocument(doc);
            await cmd('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
