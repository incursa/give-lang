// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');

async function until(label, check) {
    for (let i = 0; i < 200; i++) {
        if (await check()) return;
        await new Promise(resolve => setTimeout(resolve, 100));
    }
    throw new Error('Timed out waiting for ' + label);
}

exports.run = async () => {
    const api = require('vscode');
    const cmd = (name, ...args) => api.commands.executeCommand(name, ...args);
    const doc = await api.workspace.openTextDocument(api.Uri.file(process.env.GIVE_PREVIEW_APP));
    const open = () => api.window.showTextDocument(doc, {viewColumn:api.ViewColumn.One, preview:false});
    const editor = await open();
    await api.extensions.getExtension('incursa.monadsharp-research').activate();
    const original = doc.getText();
    const at = text => {
        const index = original.indexOf(text);
        assert.notEqual(index, -1, text);
        return doc.positionAt(index);
    };
    const call = at('SheetsPerCopy(job');
    const hover = async () => (await cmd('vscode.executeHoverProvider', doc.uri, call))
        .some(h => h.contents.some(c => /Give.*int.*SheetsPerCopy/.test(c.value ?? c)));
    await until('Give hover on helper call', hover);
    const diagnostics = () => api.languages.getDiagnostics(doc.uri);
    assert.deepEqual(diagnostics(), []);
    const list = await cmd('vscode.executeCompletionItemProvider', doc.uri, call);
    assert(list.items.some(i => i.label === 'SheetsPerCopy'));
    const defs = await cmd('vscode.executeDefinitionProvider', doc.uri, call);
    assert(defs.some(d => (d.range ?? d.targetSelectionRange).start.line === at('int SheetsPerCopy').line),
        JSON.stringify(defs));
    const arg = at('job.pages');
    assert(await editor.edit(e => e.replace(new api.Range(arg, arg.translate(0, 9)), 'true')));
    const isMismatch = d => d.code === 'MS5108' && d.range.contains(arg);
    await until('type mismatch', () => diagnostics().some(isMismatch));
    const mismatch = diagnostics().find(isMismatch);
    // Address the temporary editor directly during startup. The global Undo
    // command can still target another control while the window is opening.
    assert(await editor.edit(e => e.replace(new api.Range(arg, arg.translate(0, 4)), 'job.pages')));
    await until('diagnostics recovery before save', () => !diagnostics().length && doc.getText() === original);
    assert(await doc.save());
    assert(!doc.isDirty);
    assert.equal(JSON.parse(await cmd('monadsharp.runGive', {input:'14'})), '48');
    await until('result beside source', () => api.window.visibleTextEditors.some(e =>
        e.document.languageId === 'json' && e.document.getText().trim() === '"48"'));
    assert.equal(api.window.activeTextEditor?.document.uri.toString(), doc.uri.toString());
    let session;
    const stops = [];
    const tracker = api.debug.registerDebugAdapterTrackerFactory('give-replay', {
        createDebugAdapterTracker(s) {
            session = s;
            return {onDidSendMessage(m) { if (m.event === 'stopped') stops.push(m.body); }};
        }
    });
    const bp = new api.SourceBreakpoint(new api.Location(doc.uri, new api.Position(call.line, 0)));
    api.debug.addBreakpoints([bp]);
    try {
        assert(await cmd('monadsharp.replayGive', {input:'14'}));
        await until('entry', () => stops.length === 1);
        const thread = {threadId:1};
        const stack = async () => (await session.customRequest('stackTrace', thread)).stackFrames[0];
        assert.equal((await stack()).line, at('int main').line + 1);
        await session.customRequest('continue', thread);
        await until('breakpoint', () => stops.length === 2);
        assert.equal(stops[1].reason, 'breakpoint');
        assert.equal((await stack()).line, call.line + 1);
        const {scopes} = await session.customRequest('scopes',{frameId:1});
        const {variables} = await session.customRequest('variables',{variablesReference:scopes[0].variablesReference});
        assert.equal(variables.find(v => v.name === 'Value').value, '48');
        await session.customRequest('stepBack', thread);
        await until('reverse step', () => stops.length === 3);
        assert.equal((await stack()).line, at('var job').line + 1);
    } finally {
        if (session) await api.debug.stopDebugging(session);
        api.debug.removeBreakpoints([bp]);
        tracker.dispose();
    }
    // Package mode uses only the selected open documents. Check an import,
    // a private helper error and its repair in the same extension host.
    async function source(name, text) {
        const file = api.Uri.joinPath(doc.uri, '..', name + '.gv');
        await fs.writeFile(file.fsPath, text);
        const source = await api.workspace.openTextDocument(file);
        await api.window.showTextDocument(source, {preview:false});
        return source;
    }
    // Start from a genuine blank editor. A snippet must not create a project
    // or run code until the user explicitly requests each action.
    const greeting = await source('Hello', '');
    const greetEditor = api.window.activeTextEditor;
    const suggestions = () => cmd('vscode.executeCompletionItemProvider', greeting.uri,
        greeting.positionAt(greeting.getText().length));
    const hasStarter = items => items.find(i => i.label === 'console' && i.insertText instanceof api.SnippetString);
    assert(hasStarter((await suggestions()).items));
    const lens = await cmd('vscode.executeCodeLensProvider', greeting.uri);
    assert(lens.some(l => l.command?.command === 'monadsharp.suggest'));
    assert(lens.some(l => l.command?.command === 'monadsharp.createProject'));
    assert(await greetEditor.edit(edit => edit.insert(new api.Position(0,0), 'Console.')));
    const item = (await suggestions()).items.find(i => i.label === 'console.WriteLine');
    assert(item && item.range && item.insertText instanceof api.SnippetString);
    assert(await greetEditor.insertSnippet(item.insertText, item.range));
    assert.equal(greeting.getText().replace(/\s+/g, ' ').trim(), 'namespace Learn; import Give.Console; public int main() { Console.WriteLine("Hello, Give!"); return 0; }');
    assert(await greeting.save());
    assert(!(await hasProject()));
    async function hasProject() {
        try { return await fs.readFile(greeting.fileName + '.json','utf8'); }
        catch (error) { if (error.code === 'ENOENT') return false; throw error; }
    }
    assert(await cmd('monadsharp.createProject'));
    assert.deepEqual(JSON.parse(await hasProject()),{schema:'give.project.v3',source:'Hello.gv'});
    await until('text project attached', () => !api.languages.getDiagnostics(greeting.uri).length);
    assert.equal(await cmd('monadsharp.runGive'), 'Hello, Give!\n');
    await until('Give output channel', () => api.workspace.textDocuments.some(d =>
        d.uri.scheme === 'output' && d.getText().includes('Hello, Give!')));
    const endQuote = greeting.positionAt(greeting.getText().indexOf('");') + 1);
    assert(await greetEditor.edit(edit => edit.insert(endQuote, ' + " Me"')));
    assert(await greeting.save());
    assert.equal(await cmd('monadsharp.runGive'), 'Hello, Give! Me\n');
    const words = 'namespace Lesson; import Give.Console;\n' +
        'public int main() { Console.WriteLine(Title); return 0; }\n' +
        'private const string Title = "💡e\\u0301" + "' + 'x'.repeat(120) + '";';
    assert(await greetEditor.edit(e => e.replace(new api.Range(greeting.positionAt(0),
        greeting.positionAt(greeting.getText().length)),words)));
    const wordPosition = at => greeting.positionAt(words.indexOf(at));
    await until('decoded string hover', async () =>
        (await cmd('vscode.executeHoverProvider', greeting.uri, wordPosition('💡')))
            .some(h => h.contents.some(c => /7 UTF-8 bytes · 3 Unicode scalars · 4 UTF-16 units/.test((c.value ?? c).replaceAll('&nbsp;', ' ')))));
    const constants = await cmd('vscode.executeDefinitionProvider',greeting.uri,wordPosition('Title'));
    assert(constants.some(d => (d.range ?? d.targetSelectionRange).start.line === 2));
    assert.deepEqual(api.languages.getDiagnostics(greeting.uri), []);
    assert(await greeting.save());
    assert.equal(await cmd('monadsharp.runGive'), '💡e\u0301'+'x'.repeat(120)+'\n');
    assert(!(await suggestions()).items.some(i => i.label === 'console'));
    const welcome = await fs.readFile(require('node:path').resolve(__dirname, '../../../examples/learn/Welcome.gv'),'utf8');
    assert(await greetEditor.edit(e => e.replace(new api.Range(greeting.positionAt(0),
        greeting.positionAt(greeting.getText().length)),welcome)));
    assert(await greeting.save());
    const onMethod = greeting.positionAt(welcome.indexOf('.Greeting')+1);
    await until('string member after call', async () => {
        const list = await cmd('vscode.executeCompletionItemProvider', greeting.uri, onMethod);
        return list.items.some(i => i.label === 'Greeting' && i.detail?.includes('string Greeting()'));
    });
    const found = await cmd('vscode.executeDefinitionProvider',greeting.uri,onMethod);
    assert(found.some(d => (d.range ?? d.targetSelectionRange).start.line ===
        greeting.positionAt(welcome.lastIndexOf('Greeting()')).line));
    assert.deepEqual(api.languages.getDiagnostics(greeting.uri), []);
    assert.equal(await cmd('monadsharp.runGive'), 'Hello, Give!\n');
    // A deliberate nonzero console status still has normal output. Check
    // both nested uses of the outer binding before running the negative arm.
    const boxesPath = require('node:path').resolve(__dirname, '../../../examples/learn/Boxes.gv');
    await fs.copyFile(boxesPath + '.json', api.Uri.joinPath(doc.uri, '..', 'Boxes.gv.json').fsPath);
    const boxes = await source('Boxes', await fs.readFile(boxesPath, 'utf8'));
    const code = boxes.getText();
    const variable = boxes.positionAt(code.indexOf('count ='));
    const uses = [...code.matchAll(/\bcount \+/g)];
    assert.equal(uses.length, 2);
    await until('Boxes project with nested returns', async () =>
        (await cmd('vscode.executeHoverProvider', boxes.uri, boxes.positionAt(code.indexOf('FormatInt'))))
            .some(h => h.contents.some(c => /Give.*FormatInt/.test(c.value ?? c))));
    assert.deepEqual(api.languages.getDiagnostics(boxes.uri), []);
    for (const use of uses) {
        const sites = await cmd('vscode.executeDefinitionProvider', boxes.uri, boxes.positionAt(use.index + 1));
        assert(sites.some(d => (d.range ?? d.targetSelectionRange).start.isEqual(variable)));
    }
    const elsewhere = await cmd('vscode.executeCompletionItemProvider', boxes.uri,
        boxes.positionAt(code.indexOf('0;')));
    assert(elsewhere.items.some(i => i.label === 'boxes') && !elsewhere.items.some(i => i.label === 'count'));
    assert.equal(await cmd('monadsharp.runGive', {input:'-1'}), 'Enter a nonnegative box count.\n');
    await until('console output with normal nonzero status', () => api.workspace.textDocuments.some(d =>
        d.uri.scheme === 'output' && /Enter a nonnegative box count\.\r?\nProcess exited with status 1\r?\n/.test(d.getText())));
    assert.equal(await cmd('monadsharp.runGive', {input:'7'}), '7 boxes hold 42 pencils.\n');
    const packingPath = require('node:path').resolve(__dirname, '../../../examples/learn/Packing.gv');
    await fs.copyFile(packingPath + '.json', api.Uri.joinPath(doc.uri, '..', 'Packing.gv.json').fsPath);
    const packing = await source('Packing', await fs.readFile(packingPath, 'utf8'));
    const packingEditor = api.window.activeTextEditor;
    const inside = packing.positionAt(packing.getText().indexOf('{{pencils}}') + 2);
    const declared = packing.positionAt(packing.getText().indexOf('pencils ='));
    await until('name in a raw string expression', async () =>
        (await cmd('vscode.executeDefinitionProvider',packing.uri,inside))
            .some(d => (d.range ?? d.targetSelectionRange).start.isEqual(declared)));
    const invalidHole = () => api.languages.getDiagnostics(packing.uri)
        .find(d => d.code === 'GV2029' && d.range.start.isEqual(inside));
    assert(await packingEditor.edit(e => e.replace(new api.Range(inside,inside.translate(0,7)), 'Byte(pencils)')));
    await until('invalid byte hole', invalidHole);
    assert.equal(packing.getText(invalidHole().range), 'Byte(pencils)');
    assert(await packingEditor.edit(e => e.replace(invalidHole().range,'pencils')));
    await until('repaired interpolation', () => api.languages.getDiagnostics(packing.uri).length === 0);
    assert(await packing.save());
    const label = JSON.parse(await cmd('monadsharp.runGive', {input:'7'}));
    assert.deepEqual(JSON.parse(label),{label:'boxes',pencils:42,empty:false});
    const unwrapPath = require('node:path').resolve(__dirname, '../../../examples/learn/Unwrap.gv');
    await fs.copyFile(unwrapPath + '.json', api.Uri.joinPath(doc.uri, '..', 'Unwrap.gv.json').fsPath);
    const unwrap = await source('Unwrap', await fs.readFile(unwrapPath,'utf8'));
    const unwrapEditor = api.window.activeTextEditor;
    const dots = unwrap.positionAt(unwrap.getText().indexOf('..^1'));
    await until('borrowed range hover', async () =>
        (await cmd('vscode.executeHoverProvider',unwrap.uri,dots)).some(h =>
            h.contents.some(s => (s.value ?? s).replaceAll('\\','').includes('Retain(view)'))));
    const bound = dots.translate(0,3);
    assert(await unwrapEditor.edit(e => e.replace(new api.Range(bound,bound.translate(0,1)),'true')));
    const invalidBound = () => api.languages.getDiagnostics(unwrap.uri)
        .find(d => d.code === 'GV2032' && d.range.start.isEqual(bound));
    await until('range distance must be an int',invalidBound);
    assert.equal(unwrap.getText(invalidBound().range),'true');
    assert(await unwrapEditor.edit(e => e.replace(invalidBound().range,'1')));
    await until('repaired range', () => api.languages.getDiagnostics(unwrap.uri).length === 0);
    assert(await unwrap.save());
    assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'[café 📦]'})),'café 📦');
    const savingsPath = require('node:path').resolve(__dirname, '../../../examples/learn/Savings.gv');
    await fs.copyFile(savingsPath + '.json', api.Uri.joinPath(doc.uri, '..', 'Savings.gv.json').fsPath);
    const savings = await source('Savings', await fs.readFile(savingsPath,'utf8'));
    const deposits = savings.getText();
    const savingsEditor = api.window.activeTextEditor;
    const weekday = savings.positionAt(deposits.indexOf('week++'));
    await until('weekly index', async () =>
        (await cmd('vscode.executeHoverProvider',savings.uri,weekday)).some(h =>
            h.contents.some(s => (s.value ?? s).replaceAll('&nbsp;', ' ').includes('int week'))));
    const weekDecl = savings.positionAt(deposits.indexOf('week = 0'));
    const useSites = await cmd('vscode.executeDefinitionProvider',savings.uri,weekday);
    assert(useSites.some(s => (s.range ?? s.targetSelectionRange).start.isEqual(weekDecl)));
    const exclusive = savings.positionAt(deposits.indexOf('weeks;'));
    assert(await savingsEditor.edit(e => e.replace(new api.Range(exclusive,exclusive.translate(0,5)),'true')));
    const badLoop = () => api.languages.getDiagnostics(savings.uri)
        .find(d => d.code === 'GV2034' && d.range.start.isEqual(exclusive));
    await until('exclusive count must be an int',badLoop);
    assert.equal(savings.getText(badLoop().range),'true');
    assert(await savingsEditor.edit(e => e.replace(badLoop().range,'weeks')));
    await until('repaired count', () => api.languages.getDiagnostics(savings.uri).length === 0);
    assert(await savings.save());
    assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'65537'})),'327685');
    {
        const ordersPath = require('node:path').resolve(__dirname, '../../../examples/learn/Orders.gv');
        await fs.copyFile(ordersPath + '.json', api.Uri.joinPath(doc.uri, '..', 'Orders.gv.json').fsPath);
        const orders = await source('Orders', await fs.readFile(ordersPath,'utf8'));
        const orderText = orders.getText();
        const orderEditor = api.window.activeTextEditor;
        const orderAt = spelling => orders.positionAt(orderText.indexOf(spelling));
        await until('nested loop assignment target', async () =>
            (await cmd('vscode.executeDefinitionProvider',orders.uri,orderAt('subtotal = subtotal'))).some(s =>
                (s.range ?? s.targetSelectionRange).start.isEqual(orderAt('subtotal = 0'))));
        const visible = async position => (await cmd('vscode.executeCompletionItemProvider',orders.uri,position))
            .items.map(i => i.label);
        const inside = await visible(orderAt('subtotal + price'));
        for (const name of ['price','column','row','subtotal','total']) assert(inside.includes(name),name);
        const after = await visible(orderAt('total + subtotal'));
        assert(after.includes('row') && after.includes('subtotal') && !after.includes('price') && !after.includes('column'));
        const last = orders.positionAt(orderText.lastIndexOf('total;'));
        assert(await orderEditor.edit(e => e.replace(new api.Range(last,last.translate(0,5)),'price')));
        const escaped = () => api.languages.getDiagnostics(orders.uri)
            .find(d => d.code === 'MS5105' && d.range.start.isEqual(last));
        await until('local escaped its scope',escaped);
        assert.equal(orders.getText(escaped().range),'price');
        assert(await orderEditor.edit(e => e.replace(escaped().range,'total')));
        await until('repaired block', () => api.languages.getDiagnostics(orders.uri).length === 0);
        assert(await orders.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'3'})),'25');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/learn/Freight.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','Freight.gv.json').fsPath);
        const freight = await source('Freight',await fs.readFile(path,'utf8'));
        const text = freight.getText();
        const editor = api.window.activeTextEditor;
        const use = freight.positionAt(text.lastIndexOf('extra'));
        const field = freight.positionAt(text.indexOf('extra;'));
        await until('nested record field in a loop',async () =>
            (await cmd('vscode.executeDefinitionProvider',freight.uri,use)).some(s =>
                (s.range ?? s.targetSelectionRange).start.isEqual(field)));
        const choices = await cmd('vscode.executeCompletionItemProvider',freight.uri,use);
        for (const name of ['first','extra']) assert(choices.items.some(item=>item.label===name),name);
        assert(await editor.edit(e=>e.replace(new api.Range(use,use.translate(0,5)),'missing')));
        const error = () => api.languages.getDiagnostics(freight.uri)
            .find(d=>d.code==='MS5100' && d.range.start.isEqual(use));
        await until('unknown field in the step',error);
        assert.equal(freight.getText(error().range),'missing');
        assert(await editor.edit(e=>e.replace(error().range,'extra')));
        await until('repaired nested field',()=>api.languages.getDiagnostics(freight.uri).length===0);
        assert(await freight.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'5'})),'23');
    }
    {
        const program = 'shape Live{int n;requires Valid;} bool Valid(int n){return n!=0;} ' +
            'record Item{int n; int spare;} int main(int n){var a=Item(n,1/0);var x=9;' +
            'for(var i=0;i<1;i++){var ok=(a is Live); if(ok){x=12/a.n;}}return x;}';
        await fs.writeFile(api.Uri.joinPath(doc.uri,'..','Grouped.gv.json').fsPath,
            JSON.stringify({schema:'give.project.v3',source:'Grouped.gv'}));
        const grouped = await source('Grouped',program);
        const at = token => grouped.positionAt(program.indexOf(token));
        await until('type test target in an initializer',async () =>
            (await cmd('vscode.executeDefinitionProvider',grouped.uri,at('Live)'))).some(s =>
                (s.range ?? s.targetSelectionRange).start.isEqual(at('Live{'))));
        await until('exact Boolean type of local',async () =>
            (await cmd('vscode.executeHoverProvider',grouped.uri,at('ok)')))
                .some(h=>h.contents.some(c=>(c.value ?? c).replaceAll('&nbsp;',' ').replaceAll('\\','').includes('bool ok'))));
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'0'})),'9');
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'3'})),'4');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/learn/Tickets.gv');
        await fs.copyFile(path + '.json', api.Uri.joinPath(doc.uri, '..', 'Tickets.gv.json').fsPath);
        const tickets = await source('Tickets', await fs.readFile(path,'utf8'));
        const text = tickets.getText();
        const view = api.window.activeTextEditor;
        const at = spelling => {
            assert(text.includes(spelling),spelling);
            return tickets.positionAt(text.indexOf(spelling));
        };
        for (const [use,binding] of [['price;', 'price = 12'], ['early(guests)', 'early ='], ['count * price','count)']]) {
            await until('lexical target of ' + use, async () =>
                (await cmd('vscode.executeDefinitionProvider',tickets.uri,at(use))).some(s =>
                    (s.range ?? s.targetSelectionRange).start.isEqual(at(binding))));
        }
        await until('inferred local result', async () =>
            (await cmd('vscode.executeHoverProvider',tickets.uri,at('early(guests)')))
                .some(h => h.contents.some(c => (c.value ?? c).replaceAll('&nbsp;', ' ').replaceAll('\\','').includes('int early(int count)'))));
        const names = async spelling => (await cmd('vscode.executeCompletionItemProvider',tickets.uri,at(spelling)))
            .items.map(i => i.label);
        assert((await names('count * price')).includes('count'));
        assert(!(await names('early(guests)')).includes('count'));
        const fix = async (spelling, length, wrong, code) => {
            const start = at(spelling);
            assert(await view.edit(edit => edit.replace(new api.Range(start,start.translate(0,length)), wrong)));
            await until('local ' + code, () => api.languages.getDiagnostics(tickets.uri)
                .some(d => d.code === code && d.range.start.isEqual(start)));
            assert(await view.edit(edit => edit.replace(new api.Range(start,start.translate(0,wrong.length)), spelling.slice(0,length))));
            await until('repaired local function', () => tickets.getText() === text && !api.languages.getDiagnostics(tickets.uri).length);
        };
        await fix('guests);',6,'true','MS5108');
        await fix('return count * price;',0,'price = 9; ','GV2043');
        assert(await tickets.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'3'})),'39');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/learn/Penny.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','Penny.gv.json').fsPath);
        const penny = await source('Penny',await fs.readFile(path,'utf8'));
        const text = penny.getText();
        const view = api.window.activeTextEditor;
        const at = (spelling, offset=0) => {
            assert(text.includes(spelling),spelling);
            return penny.positionAt(text.indexOf(spelling)+offset);
        };
        for (const [token,decl] of [['+ price)', 'operator +'], ['/ 2 +', 'operator /']]) {
            await until('operator ' + token, async () =>
                (await cmd('vscode.executeDefinitionProvider',penny.uri,at(token))).some(s =>
                    (s.range ?? s.targetSelectionRange).start.isEqual(at(decl,9))));
            await until('checked choice ' + token, async () =>
                (await cmd('vscode.executeHoverProvider',penny.uri,at(token))).some(h =>
                    h.contents.some(c => /Cents.*operator.*checked/.test(c.value ?? c))));
        }
        const rhs = at('+ price)',2);
        assert(await view.edit(edit => edit.replace(new api.Range(rhs,rhs.translate(0,5)),'1')));
        await until('unit mismatch', () => api.languages.getDiagnostics(penny.uri).some(d =>
            d.code === 'MS5108' && d.range.start.isEqual(at('+ price)')) && d.message.includes('(Cents, int)')));
        assert(await view.edit(edit => edit.replace(new api.Range(rhs,rhs.translate(0,1)),'price')));
        await until('repaired sum', () => !api.languages.getDiagnostics(penny.uri).length && penny.getText()===text);
        assert(await penny.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'1'})),'1');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/text/Letters.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','Letters.gv.json').fsPath);
        const letters = await source('Letters',await fs.readFile(path,'utf8'));
        const text = letters.getText(), view = api.window.activeTextEditor;
        const at = part => letters.positionAt(text.indexOf(part));
        await until('Unicode scalar loop item', async () =>
            (await cmd('vscode.executeHoverProvider',letters.uri,at('letter =='))).some(h =>
                h.contents.some(s => (s.value ?? s).replaceAll('&nbsp;', ' ').includes('char letter'))));
        const defs = await cmd('vscode.executeDefinitionProvider',letters.uri,at('letter =='));
        assert(defs.some(s => (s.range ?? s.targetSelectionRange).start.isEqual(at('letter in'))));
        const start = at('label) {\n        if');
        assert.equal(letters.getText(new api.Range(start,start.translate(0,5))),'label');
        assert(await view.edit(e => e.replace(new api.Range(start,start.translate(0,5)),'false')));
        await until('Boolean is not iterable',()=>api.languages.getDiagnostics(letters.uri)
            .some(d=>d.code==='GV2034' && d.range.start.isEqual(start)));
        assert(await view.edit(e => e.replace(new api.Range(start,start.translate(0,5)),'label')));
        await until('repaired string source',()=>api.languages.getDiagnostics(letters.uri).length===0);
        assert(await letters.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'A🎸!stop'})),'2');
    }
    {
        const path = require('node:path').resolve(__dirname,'../../../examples/text/HexDigit.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','HexDigit.gv.json').fsPath);
        const demo = await source('HexDigit',await fs.readFile(path,'utf8'));
        const code = demo.getText(), view = api.window.activeTextEditor;
        const at = label => demo.positionAt(code.indexOf(label));
        await until('byte table declaration', async () =>
            (await cmd('vscode.executeHoverProvider',demo.uri,at('Digits['))).some(h =>
                h.contents.some(s=>(s.value ?? s).replaceAll('&nbsp;',' ').includes('const bytes Digits'))));
        const defs = await cmd('vscode.executeDefinitionProvider',demo.uri,at('Digits['));
        assert(defs.some(s=>(s.range ?? s.targetSelectionRange).start.isEqual(at('Digits ='))));
        const initializer = 'Utf8("0123456789abcdef")', invalid = 'Unhex("012z")';
        const pos = at(initializer);
        assert.equal(demo.getText(new api.Range(pos,pos.translate(0,initializer.length))),initializer);
        assert(await view.edit(e=>e.replace(new api.Range(pos,pos.translate(0,initializer.length)),invalid)));
        await until('bad table',()=>api.languages.getDiagnostics(demo.uri)
            .some(d=>d.code==='GV2015' && d.range.start.isEqual(pos)));
        assert(await view.edit(e=>e.replace(new api.Range(pos,pos.translate(0,invalid.length)),initializer)));
        await until('table restored',()=>!api.languages.getDiagnostics(demo.uri).length);
        assert(await demo.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'42'})),'0x2a');
    }
    {
        const path = require('node:path').resolve(__dirname,'../../../examples/text/HexInput.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','HexInput.gv.json').fsPath);
        const hex = await source('HexInput',await fs.readFile(path,'utf8'));
        const text = hex.getText(), view = api.window.activeTextEditor;
        const start = hex.positionAt(text.indexOf('.value')+1);
        await until('inferred bytes payload', async () =>
            (await cmd('vscode.executeHoverProvider',hex.uri,start)).some(h =>
                h.contents.some(s => (s.value ?? s).replaceAll('&nbsp;', ' ').includes('bytes BytesResult.value'))));
        const members = await cmd('vscode.executeCompletionItemProvider',hex.uri,start);
        for (const name of ['ok','error','value']) assert(members.items.some(i=>i.label===name));
        const span = new api.Range(start,start.translate(0,5));
        assert.equal(hex.getText(span),'value');
        assert(await view.edit(e=>e.replace(span,'other')));
        await until('unknown result field',()=>api.languages.getDiagnostics(hex.uri)
            .some(d=>d.range.contains(start) && d.severity===api.DiagnosticSeverity.Error));
        assert(await view.edit(e=>e.replace(span,'value')));
        await until('repaired result field',()=>api.languages.getDiagnostics(hex.uri).length===0);
        assert(await hex.save());
        assert.equal(await cmd('monadsharp.runGive',{input:'00AbFf'}),'00abff\n');
        assert.equal(await cmd('monadsharp.runGive',{input:'0g'}),'Expected pairs of hex digits.\n');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/learn/Signals.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','Signals.gv.json').fsPath);
        const signals = await source('Signals',await fs.readFile(path,'utf8'));
        const text = signals.getText(), view = api.window.activeTextEditor;
        const at = (fragment, offset=0) => signals.positionAt(text.indexOf(fragment)+offset);
        await until('Unicode scalar hover',async () =>
            (await cmd('vscode.executeHoverProvider',signals.uri,at('✓'))).some(h =>
                h.contents.some(c => /char.*U\+2713/.test((c.value ?? c).replaceAll('\\+', '+')))));
        await until('bit update completion',async () =>
            (await cmd('vscode.executeCompletionItemProvider',signals.uri,at('WithBit'))).items.some(i =>
                i.label==='WithBit' && /byte WithBit/.test(i.detail)));
        const start = at('reply[0] = 1',11);
        assert.equal(signals.getText(new api.Range(start,start.translate(0,1))),'1');
        assert(await view.edit(edit=>edit.replace(new api.Range(start,start.translate(0,1)),'2')));
        await until('invalid bit assignment',()=>api.languages.getDiagnostics(signals.uri)
            .some(d=>d.code==='GV2074' && d.range.start.isEqual(start)));
        assert(await view.edit(edit=>edit.replace(new api.Range(start,start.translate(0,1)),'1')));
        await until('repaired bit assignment',()=>!api.languages.getDiagnostics(signals.uri).length && signals.getText()===text);
        assert(await signals.save());
        assert.equal(JSON.parse(await cmd('monadsharp.runGive',{input:'170'})),'✓ 170 → 43');
    }
    {
        const path = require('node:path').resolve(__dirname, '../../../examples/learn/Cards.gv');
        await fs.copyFile(path + '.json',api.Uri.joinPath(doc.uri,'..','Cards.gv.json').fsPath);
        const cards = await source('Cards',await fs.readFile(path,'utf8'));
        const text = cards.getText();
        const view = api.window.activeTextEditor;
        const position = cards.positionAt(text.indexOf('10}}') + 4);
        const warnings = () => api.languages.getDiagnostics(cards.uri);
        assert(await view.edit(edit => edit.insert(position,',')));
        await until('JSON trailing comma', () => warnings().some(d => d.code === 'JSON003'));
        const [warning] = warnings();
        assert.equal(warning.severity,api.DiagnosticSeverity.Warning);
        assert(warning.range.start.isEqual(position));
        assert.equal(cards.getText(warning.range),',');
        assert(await cards.save());
        const run = async () => JSON.parse(await cmd('monadsharp.runGive',{input:'10'}));
        const invalid = await run();
        assert(invalid.includes('true,'));
        assert.throws(() => JSON.parse(invalid),SyntaxError);
        const actions = await cmd('vscode.executeCodeActionProvider',cards.uri,warning.range,'quickfix',10);
        const fix = actions.find(action => action.title.includes('trailing comma'));
        assert(fix?.edit);
        assert(await api.workspace.applyEdit(fix.edit));
        await until('JSON fix', () => !warnings().length && cards.getText()===text);
        assert(await cards.save());
        assert.deepEqual(JSON.parse(await run()),{card:{name:'🎟️',next:11,earned:true}});
    }
    await open();
    const prices = await source('Prices', 'namespace Shop;\nprivate int Rate(int n){return n * 3;}\npublic int Price(int n){return Rate(n);}');
    const receipt = await source('Receipt', 'namespace Retail;\nimport Shop;\npublic int Total(int n){return Price(n);}');
    const reply = await cmd('monadsharp.bindGivePackage', [prices.uri,receipt.uri]);
    assert.deepEqual(reply, {documents:2,entries:2,valid:true});
    const lookup = receipt.positionAt(receipt.getText().indexOf('Price(n)') + 2);
    const targets = await cmd('vscode.executeDefinitionProvider', receipt.uri, lookup);
    assert(targets.some(d => (d.uri ?? d.targetUri).toString() === prices.uri.toString()), JSON.stringify(targets));
    const imports = await cmd('vscode.executeCompletionItemProvider', receipt.uri, lookup);
    assert(imports.items.some(i => i.label === 'Price'));
    const editing = await api.window.showTextDocument(prices);
    const start = prices.positionAt(prices.getText().indexOf('n * 3'));
    assert(await editing.edit(e => e.replace(new api.Range(start,start.translate(0,5)), 'Broken(n)')));
    await until('package diagnostic', () => api.languages.getDiagnostics(prices.uri)
        .some(d => d.code === 'MS5106' && d.range.contains(start)));
    assert(await editing.edit(e => e.replace(new api.Range(start,start.translate(0,9)), 'n * 3')));
    await until('package repair before save', () => !api.languages.getDiagnostics(prices.uri).length);
    assert.equal(prices.getText(), await fs.readFile(prices.fileName, 'utf8'));
    assert(await prices.save());
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents, 0);
    // Use editable copies of the real sources without the CLI manifests.
    // Resolve a helper, a conditional receiver and its nested imported field.
    const calendar = {};
    for (const name of ['Instants','Periods','Move','Agenda']) {
        const file = require('node:path').resolve(__dirname, '../../../examples/periods/' + name + '.gv');
        calendar[name] = await source(name, await fs.readFile(file, 'utf8'));
    }
    assert.deepEqual(await cmd('monadsharp.bindGivePackage', Object.values(calendar).map(d => d.uri)),
        {documents:4, entries:2, valid:true});
    const agenda = calendar.Agenda;
    const position = name => {
        const index = agenda.getText().indexOf(name);
        assert(index >= 0, name);
        return agenda.positionAt(index);
    };
    const offers = await cmd('vscode.executeCompletionItemProvider', agenda.uri, position('Move(original'));
    assert(offers.items.some(i => i.label === 'Move' && /Period/.test(i.detail)));
    for (const [token, declaration] of [['Move(original','Move'],['end.ticks','Periods'],['ticks;','Instants']]) {
        const defs = await cmd('vscode.executeDefinitionProvider', agenda.uri, position(token).translate(0,1));
        assert(defs.some(d => (d.uri ?? d.targetUri).toString() === calendar[declaration].uri.toString()), token);
    }
    const agendaEditor = await api.window.showTextDocument(agenda);
    const argument = position('newStart) }');
    assert(await agendaEditor.edit(e => e.replace(new api.Range(argument, argument.translate(0,8)), 'accept')));
    await until('wrong argument type in the selected arm', () => api.languages.getDiagnostics(agenda.uri)
        .some(d => d.code === 'MS5108' && d.range.contains(argument)));
    assert(await agendaEditor.edit(e => e.replace(new api.Range(argument, argument.translate(0,6)), 'newStart')));
    await until('repaired Period update before save', () => !api.languages.getDiagnostics(agenda.uri).length);
    assert.equal(agenda.getText(), await fs.readFile(agenda.fileName, 'utf8'));
    assert(await agenda.save());
    assert.equal((await cmd('monadsharp.detachGivePackage')).documents, 0);
    await require('./applicationHost.cjs')(api, until);
    await require('./packageHost.cjs')(api, until);
    await require('./readingsHost.cjs')(api, until);
    await fs.writeFile(process.env.GIVE_PREVIEW_RESULT, 'PASS VS Code ' + api.version +
        ' · Booklet.gv · hover, completion, definition, ' + mismatch.code +
        ', recovery, Run 48, breakpoint line ' + (call.line + 1) + ', value 48, reverse step, console starter, named Unicode constants and decoded sizes, string method completion and Run, Output, Boxes scope and exit 1, Packing interpolation repair and Run, Unwrap range repair and Run, Savings loop navigation, repair and Run, Orders nested scopes, repair and Run, Freight field completion, repair and Run, grouped type test, navigation, hover and Run, Tickets capture, repair and Run, Penny operators, repair and Run, Letters scalar iteration, repair and Run, HexDigit byte table, repair and Run, HexInput fields, repair and both statuses, Signals scalar hover, bit edit, repair and Run, Cards JSON warning, Run and quick fix, two-file package navigation and four-file Period completion, five-file application, live BCL edit, repair and manifest detach, Readings helper navigation, unsaved repair and Run, both pinned library orders\n');
};
