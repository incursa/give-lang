// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');

// The three order bindings must stay distinct through edits and re-resolution.
module.exports = async function updateHost(api, until) {
    const root = path.resolve(__dirname,'../../..');
    const sample = path.join(root,'examples/learn/Adjustments.gv');
    const source = await fs.readFile(sample,'utf8');
    const dir = await fs.mkdtemp(path.join(root,'tmp/update-host.'));
    const file = path.join(dir,'Adjustments.gv');
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    let doc, output;
    const show = ()=>api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    function at(token) {
        const offset = doc.getText().indexOf(token);
        assert(offset>=0,token);
        return doc.positionAt(offset);
    }
    const query = (method,token)=>cmd('vscode.execute'+method+'Provider',doc.uri,at(token));
    async function hover(token) {
        const items = await query('Hover',token);
        return items.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n')
            .replaceAll('&nbsp;',' ').replaceAll('\\','');
    }
    async function resolves(use,decl) {
        return (await query('Definition',use)).some(d=>
            (d.uri ?? d.targetUri).toString()===doc.uri.toString() &&
            (d.range ?? d.targetSelectionRange).start.isEqual(at(decl)));
    }
    async function edit(text) {
        const editor = await show();
        const range = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(e=>e.replace(range,text)));
    }
    const errors = ()=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    async function verified() {
        await until(async()=>!errors().length && await resolves('mut order.Charge(75)','order = Standard'));
        assert.match(await hover('Charge(75)'),/mut operation void Charge\(int amount\)/);
        assert.match(await hover('Discount(discount'),/void Discount\(int amount, mut Receipt order\)/);
        for (const [use,target] of [
            ['Charge(75)','Charge(int'], ['Discount(discount','Discount(int'],
            ['self = Receipt','operation void Charge'], ['self.cents','operation void Charge'],
            ['order = Receipt(order','order) {'], ['order.cents -','order) {'],
            ['order.Charge(125)','order = Receipt(500)'], ['order.Charge(75)','order = Standard'],
            ['mut order);','order = Standard'], ['order);','order = Standard'],
            ['order.cents}','order = Standard']
        ]) assert(await resolves(use,target),use);
        const refs = await query('Reference','order = Standard');
        const includes = word=>refs.some(r=>r.uri.toString()===doc.uri.toString() && r.range.start.isEqual(at(word)));
        assert(includes('order.Charge(75)') && includes('order);') && includes('order.cents}'));
        assert(!includes('order.Charge(125)') && !includes('order = Receipt(order'));
    }
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        await fs.copyFile(sample+'.json',file+'.json');
        await fs.writeFile(file,source);
        doc = await api.workspace.openTextDocument(api.Uri.file(file));
        await show();
        await verified();
        const prior = new Set(api.workspace.textDocuments);
        const result = await cmd('monadsharp.runGive',{input:'50'});
        assert.equal(JSON.parse(result),'Before 700, after 650, standard 625');
        output = api.workspace.textDocuments.find(d=>!prior.has(d) && d.isUntitled && d.getText()===result);

        // A frozen constant cannot supply either kind of writable place.
        for (const [original,bad] of [
            ['mut order.Charge(75)','mut Standard.Charge(75)'],
            ['mut order);','mut Standard);']
        ]) {
            await edit(source.replace(original,bad));
            await until(()=>errors().some(d=>d.code==='GV2043' && d.range.start.isEqual(at(bad.slice(4)))));
            assert.deepEqual(await query('Definition',bad),[]);
            assert.doesNotMatch(await hover(bad),/Replace this binding/);
        }
        await edit('// moved 🎯\n'+source);
        await verified();
        assert(doc.isDirty);
        assert.equal(await fs.readFile(file,'utf8'),source);
        console.log('PASS desktop update markers, writes and reads, saved Give run, frozen target refusal and moved repair');
    } finally {
        try {
            for (const opened of [output,doc]) if (opened && !opened.isClosed) {
                await api.window.showTextDocument(opened,{preview:false});
                await cmd('workbench.action.revertAndCloseActiveEditor');
            }
        } finally { await fs.rm(dir,{recursive:true,force:true}); }
    }
};
