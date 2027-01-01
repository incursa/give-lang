// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');

const consumer = `namespace Shop;
import Give.Predicates;
import Give.Rates;
public theorem Bill(int[] fees, int n) proves fees[n] == n + n {
    requires ForAll<int>(fees, (int i) => fees[i] == i + i);
    requires InBounds<int>(fees, n);
    by Use(DoubleRate, fees, n, 0, 1);
}`;

module.exports = async function theoremHost(api, until) {
    const root = path.resolve(__dirname,'../../..');
    const dir = await fs.mkdtemp(path.join(root,'tmp/theorem-host.'));
    const docs = [];
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const show = doc=>api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    const sample = name=>fs.readFile(path.join(root,'examples/collections/predicates',name),'utf8');
    async function open(name,text) {
        const file = path.join(dir,name);
        await fs.writeFile(file,text);
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        docs.push(doc);
        await show(doc);
        return doc;
    }
    function at(doc,token) {
        const i = doc.getText().indexOf(token);
        assert(i>=0,token);
        return doc.positionAt(i);
    }
    const query = (method,doc,token)=>cmd('vscode.execute'+method+'Provider',doc.uri,at(doc,token));
    async function hover(doc,token) {
        const items = await query('Hover',doc,token);
        return items.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n')
            .replaceAll('&nbsp;',' ').replaceAll('\\','');
    }
    async function links(method,from,token,owner,target) {
        return (await query(method,from,token)).some(d=>
            (d.uri ?? d.targetUri).toString()===owner.uri.toString() &&
            (d.range ?? d.targetSelectionRange).start.isEqual(at(owner,target)));
    }
    async function replace(doc,text) {
        const editor = await show(doc);
        const whole = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(e=>e.replace(whole,text)));
    }
    const errors = doc=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        await fs.writeFile(path.join(dir,'Colocated.gv.json'),await sample('Colocated.gv.json'));
        const single = await open('Colocated.gv',await sample('Colocated.gv'));
        await until(async()=>/inferred proof/.test(await hover(single,'OrdinalRead(')));
        assert(await links('Definition',single,'ForAll<int>',single,'ForAll<T>'));
        assert(await links('Definition',single,'predicate(j)',single,'predicate)'));

        const original = await sample('Predicates.gv');
        const helpers = await open('Predicates.gv',original);
        const laws = await open('RateLaws.gv',await sample('RateLaws.gv'));
        const use = await open('Shop.gv',consumer);
        const group = [helpers,laws,use];
        const bound = await cmd('monadsharp.bindGiveLibrary',{sources:group.map(doc=>doc.uri),modules:[],recordEntries:[]});
        assert.deepEqual(bound,{documents:3,entries:0,valid:true});
        const ready = async()=>group.every(d=>!errors(d).length) &&
            /inferred proof/.test(await hover(laws,'DoubleRate(')) &&
            await links('Definition',laws,'ForAll<int>',helpers,'ForAll<T>') &&
            await links('Definition',use,'DoubleRate,',laws,'DoubleRate(') &&
            await links('Reference',laws,'DoubleRate(',use,'DoubleRate,');
        await until(ready);
        assert(await links('Definition',laws,'row] == row + 7',laws,'row) => rates[row] == row + 7'));
        assert(await links('Definition',use,'InBounds<int>',helpers,'InBounds<T>'));
        await show(laws);
        assert.equal(await cmd('monadsharp.runGivePackage',{entry:'Give.Rates.DoubleRate',input:'[]'}),undefined);

        // Still valid ordinary Give, but the body no longer supplies evidence.
        const opaque = original.replace(/for \(var j[\s\S]*?return true;/,'return true;');
        assert.notEqual(opaque,original);
        await replace(helpers,opaque);
        await until(()=>group.some(doc=>errors(doc).some(d=>d.code==='GV2115' || /proof unknown/i.test(d.message))));
        assert.doesNotMatch(await hover(laws,'DoubleRate('),/checked theorem|inferred proof/);
        assert.deepEqual(await query('Definition',use,'DoubleRate,'),[]);
        assert.deepEqual(await query('Definition',laws,'ForAll<int>'),[]);
        assert(!(await links('Reference',laws,'DoubleRate(',use,'DoubleRate,')));
        await replace(helpers,'// moved 🎯\n'+original);
        await until(ready);
        assert(helpers.isDirty);
        assert.equal(await fs.readFile(helpers.fileName,'utf8'),original);
        console.log('PASS desktop theorem navigation, inferred references, zero entries, unsaved invalidation and moved repair');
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
