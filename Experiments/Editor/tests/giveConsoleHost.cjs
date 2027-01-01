// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

module.exports = async function giveConsoleHost(api,until,root = path.resolve(__dirname,'../../..')) {
    const extension=api.extensions.getExtension('incursa.monadsharp-research');
    await extension.activate();
    // Observe the saved-project transition through VS Code. The test driver
    // and an installed extension can have separate module caches.
    const attached = async doc => !(await api.commands.executeCommand('vscode.executeCodeLensProvider',doc.uri))
        .some(lens=>lens.command?.command==='monadsharp.createProject');
    const fixtures=path.resolve(__dirname,'../../ConsoleChecks');
    const dir = await fs.mkdtemp(path.join(root,'tmp/console-host.'));
    const docs = [];
    const command = (name,...args)=>api.commands.executeCommand(name,...args);
    const show = doc=>api.window.showTextDocument(doc,{preview:false,viewColumn:api.ViewColumn.One});
    const errors = doc=>api.languages.getDiagnostics(doc.uri).filter(d=>d.severity===api.DiagnosticSeverity.Error);
    const file = name=>path.join(dir,name+'.gv');
    async function project(name,text) {
        await fs.writeFile(file(name),text);
        await fs.writeFile(file(name)+'.json',JSON.stringify({schema:'give.project.v3',source:name+'.gv'}));
        const doc=await api.workspace.openTextDocument(api.Uri.file(file(name)));
        docs.push(doc);
        await show(doc);
        assert.equal(doc.languageId,'monadsharp');
        await until(()=>attached(doc));
        return doc;
    }
    let terminal, running;
    let openedForCaps=false;
    const watch=api.window.onDidOpenTerminal(t=>{
        if (t.name==='Give · Ask.gv') terminal=t;
        if (t.name==='Give · Caps.gv') openedForCaps=true;
    });
    try {
        const original = 'namespace Learn;\nimport Give.Console;\npublic int main(){\n    int x = 5;\n'+
            '    Console.WriteLine("Value of x: " + x);\n    x = x + 10;\n    Console.WriteLine("New value of x: " + x);\n    return 0;\n}\n';
        const doc=await project('Both',original);
        const plus = () => doc.positionAt(doc.getText().indexOf('+ x);'));
        const hover = async ()=>(await command('vscode.executeHoverProvider',doc.uri,plus()))
            .some(h=>h.contents.some(c=>(c.value ?? c).includes('FormatInt')));
        await until(async()=>!errors(doc).length && await hover());
        const fixes = async range=>await command('vscode.executeCodeActionProvider',doc.uri,range,api.CodeActionKind.QuickFix.value) ?? [];
        assert(!(await fixes(new api.Range(plus(),plus()))).some(a=>a.title.includes('FormatInt')));
        const editor=await show(doc);
        const replace = value=>editor.edit(e=>e.replace(new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length)),value));
        assert(await replace(original.replace('"Value of x: " + x','x + " before"')));
        const d=await until(()=>errors(doc).find(e=>e.code==='MS5108'));
        const fix=(await fixes(d.range)).find(a=>a.title==='Format this integer with FormatInt');
        assert(fix?.edit);
        assert(await api.workspace.applyEdit(fix.edit));
        await until(()=>!errors(doc).length);
        assert.equal(doc.getText(),original.replace('"Value of x: " + x','FormatInt(x) + " before"'));
        assert(doc.isDirty);
        assert.equal(await fs.readFile(file('Both'),'utf8'),original);
        assert(await replace(original));
        await until(async()=>!errors(doc).length && await hover());
        assert(await doc.save());
        assert.equal(doc.languageId,'monadsharp');
        await until(()=>attached(doc));
        assert.equal(await command('monadsharp.runGive',doc.uri),'Value of x: 5\nNew value of x: 15\n');
        const prompt=await fs.readFile(path.join(fixtures,'Prompt.gv'),'utf8');
        const ask=await project('Ask',prompt);
        await until(()=>!errors(ask).length);
        assert.equal(await command('monadsharp.runGive',{input:'Kim\r\n3\r\n'}),'Name? Count? Kim: 3');
        assert.equal(terminal,undefined);
        running=command('monadsharp.runGive',ask.uri);
        await until(()=>terminal);
        terminal.sendText('Jo🪁');
        terminal.sendText('4');
        assert.equal(await running,'Name? Count? Jo🪁: 4');
        await until(()=>!api.window.terminals.includes(terminal));
        assert.equal(await fs.readFile(file('Ask'),'utf8'),prompt);
        const details=await fs.readFile(path.join(fixtures,'Details.gv'),'utf8');
        const status=await project('Details',details);
        await until(()=>!errors(status).length);
        assert.equal(await command('monadsharp.runGive',{input:'🙂x\n'}),
            'false\nfalse\nfalse\n42\n👩🏽‍💻\n128578\nx\n');
        const caps=await project('Caps','namespace Learn; import Give.Console; public int main(){'+
            'Console.WriteLine(Console.IsInteractive()); Console.WriteLineStyled(Console.DisplayWidth("界"), "bold");return 0;}');
        await until(()=>!errors(caps).length);
        assert.equal(await command('monadsharp.runGive',caps.uri),'false\n2\n');
        assert(!openedForCaps && !api.window.terminals.some(t=>t.name==='Give · Caps.gv'));
        console.log('PASS VS Code redirected Console capabilities, plain styles and grapheme calls');
        console.log('PASS VS Code typed local, direct text + int, reverse FormatInt fix, saved Run, Console pipes and interactive terminal');
    } finally {
        watch.dispose();
        terminal?.dispose();
        if (running) await running;
        for (const doc of docs) if (!doc.isClosed) {
            await show(doc);
            await command('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
