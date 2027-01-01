// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

module.exports = async function giveLanguageHost(api,until) {
    const source = path.resolve(__dirname,'../../../examples/learn/Freight.gv');
    const text = await fs.readFile(source,'utf8');
    const cmd = (name,...args)=>api.commands.executeCommand('vscode.'+name,...args);
    await api.extensions.getExtension('incursa.monadsharp-research').activate();
    const doc = await api.workspace.openTextDocument({language:'monadsharp',content:text});
    const editor = await api.window.showTextDocument(doc,{preview:false});
    const at = (needle,delta=0)=>{
        const index = doc.getText().indexOf(needle);
        assert(index>=0,needle);
        return doc.positionAt(index+delta);
    };
    const errors = ()=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    const set = async value=>assert(await editor.edit(e=>e.replace(new api.Range(doc.positionAt(0),
        doc.positionAt(doc.getText().length)),value)));
    const formatting = ()=>cmd('executeFormatDocumentProvider',doc.uri,{insertSpaces:true,tabSize:2});
    const highlights = ()=>cmd('executeDocumentHighlights',doc.uri,at('total;'));
    try {
        await until(async()=>!errors().length && (await highlights()).length===4);
        assert.equal((await highlights()).filter(h=>h.kind===api.DocumentHighlightKind.Write).length,2);
        const defs=await cmd('executeDefinitionProvider',doc.uri,at('extra }'));
        assert(defs.some(d=>(d.range ?? d.targetSelectionRange).start.isEqual(at('extra;'))));
        assert.equal((await cmd('executeReferenceProvider',doc.uri,at('extra;'))).length,2);
        assert((await cmd('executeCompletionItemProvider',doc.uri,at('extra }'))).items.some(i=>i.label==='extra'));
        assert.equal((await cmd('executeSignatureHelpProvider',doc.uri,at('7, 4',3))).activeParameter,1);
        assert((await cmd('executeDocumentSymbolProvider',doc.uri)).some(item=>item.name==='main'));
        const tokens=await cmd('provideDocumentSemanticTokens',doc.uri);
        assert(tokens?.data.length>0);
        const edit=await cmd('executeDocumentRenameProvider',doc.uri,at('total;'),'sum');
        assert.equal(edit.get(doc.uri).length,4);
        assert(await api.workspace.applyEdit(edit));
        assert(doc.getText().includes('sum = sum + price;'));
        assert(!doc.getText().includes('total'));
        const malformed = text.replace('total + price','total + missing');
        await set(malformed);
        const version = doc.version;
        await until(()=>errors().length);
        assert.deepEqual(await highlights(),[]);
        assert.deepEqual(await formatting() ?? [],[]);
        assert.equal(doc.version,version);
        assert.equal(doc.getText(),malformed);
        await set('// 💡 repaired\n'+text);
        await until(async()=>!errors().length && (await highlights()).length===4);
        const format = new api.WorkspaceEdit();
        format.set(doc.uri,await formatting());
        assert(await api.workspace.applyEdit(format));
        assert(doc.getText().includes('\n    total = total + price;\n  }'));
        assert.deepEqual(await formatting() ?? [],[]);
        assert(doc.isDirty && doc.isUntitled);
        console.log('PASS Give 101 host navigation, semantic highlights, signature help, local rename, recovery and indentation');
    } finally {
        await api.window.showTextDocument(doc);
        await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    }
};
