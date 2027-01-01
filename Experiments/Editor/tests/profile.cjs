// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');

function libraryHover(api, until, doc) {
    return async text => {
        const offset = doc.getText().indexOf(text);
        assert(offset >= 0, 'Missing ' + text);
        const pos = doc.positionAt(offset + text.indexOf('(') - 1);
        return until(async () => {
            const hovers = await api.commands.executeCommand('vscode.executeHoverProvider', doc.uri, pos);
            return hovers.flatMap(h => h.contents.map(c => c.value ?? c)).find(s => s.includes('Static CLR calls'));
        });
    };
}

async function inspectFirst(api, until, editor, expression) {
    // Exercise the real picker. Accept its first item as soon as the asynchronous
    // analysis has opened it, without assuming a fixed startup delay.
    let done = false;
    const inspection = api.commands.executeCommand('monadsharp.explainLibrary').finally(() => { done = true; });
    await until(async () => {
        if (!done) await api.commands.executeCommand('workbench.action.acceptSelectedQuickOpenItem');
        return done;
    });
    const result = await inspection;
    assert(result?.complete);
    await until(() => editor.document.getText(editor.selection) === expression);
    return result;
}

async function dialogue(api, until, editor) {
    const doc = editor.document;
    const hover = libraryHover(api, until, doc);
    const first = await hover('WriteLine(namePrompt)');
    assert.match(first, /ordered on terminal/);
    assert.match(first, /First on this resource/);
    assert.equal(api.languages.getDiagnostics(doc.uri).length, 0);

    const result = await inspectFirst(api, until, editor, 'WriteLine(namePrompt)');
    const meet = result.exports.find(e => e.name === 'Meet');
    const chain = meet.calls.filter(c => c.resource === 'terminal');
    assert.deepEqual(chain.map(c => c.name), ['WriteLine', 'ReadLine', 'WriteLine', 'ReadLine', 'WriteLine']);
    assert.deepEqual(chain.map(c => c.previous), [null, ...chain.slice(0, -1).map(c => c.id)]);
    assert(meet.roots.includes(chain.at(-1).id));
    for (const [source, index] of [['name = ReadLine(stream)', 1], ['city = ReadLine(stream)', 3]]) {
        const read = await hover(source);
        assert(read.includes('Meet → ReadLine · slot ' + chain[index].id + ' · ordered on terminal'));
        assert(read.includes('Previous slot ' + chain[index - 1].id + ' (WriteLine) must succeed or skip before guards'));
        assert(read.includes('Completion required via slot ' + chain.at(-1).id));
        assert(read.includes('Func<string, CancellationToken, Task<string>>'));
    }
    const greeting = await hover('Greeting(locale)');
    assert.match(greeting, /Meet → Greeting · slot \d+ · read/);
    assert.doesNotMatch(greeting, /ordered on|Previous slot|Completion required/);
    assert.match(await hover('WriteLine(message)'), /Completion required directly/);
    assert.match(await hover('ignored = ReadLine(stream)'), /Pause → ReadLine[\s\S]*Completion required via slot/);
    console.log('PASS Dialogue static terminal order, required completion and CLR picker source selection');
}

// A join waits for both groups. Repeating it has only one predecessor. The
// two final writes split the tails again, and another receiver reuses "left".
async function grouped(api, until, root) {
    const folder = await fs.mkdtemp(path.join(root, 'tmp', 'receiver-'));
    const source = 'Receiver.msf';
    const receiver = (name, groups, resource = 'pair') =>
        ({name, input:'int', output:'int', effect:'ordered', resource, groups});
    const manifest = {
        assembly:'Receiver', type:'Demo.Receiver', sources:[source], exports:['Visit'],
        clrImports:[receiver('Left', ['left']), receiver('Right', ['right']),
            receiver('Next', ['right', 'left']), receiver('Other', ['left'], 'another')]
    };
    try {
        await fs.writeFile(path.join(folder, 'Receiver.msproj.json'), JSON.stringify(manifest));
        const file = path.join(folder, source);
        await fs.writeFile(file, `int Visit(int n) {
    var a = Left(n);
    var b = Right(n);
    var join = Next(n);
    var again = Next(n);
    var c = Left(n);
    var d = Right(n);
    var independent = Other(n);
    return n;
}`);
        const editor = await api.window.showTextDocument(await api.workspace.openTextDocument(api.Uri.file(file)));
        const hover = libraryHover(api, until, editor.document);
        const join = await hover('join = Next(n)');
        assert(join.includes('ResourceMethod<Func<int, CancellationToken, Task<int>>>'));
        assert(join.includes('ordered on pair · groups right, left'));
        assert(join.includes('Reuse the provider scope for the same receiver'));
        assert(join.includes('Distinct receiver names require distinct scopes within an invocation'));
        assert(join.includes('Match groups as a set'));
        const result = await inspectFirst(api, until, editor, 'Left(n)');
        const [a, b, first, second, left, right] = result.exports[0].calls;
        assert(join.includes('Previous slots ' + a.id + ' (Left), ' + b.id + ' (Right)'));
        assert(join.includes('Completion required via slots ' + left.id + ', ' + right.id));
        assert((await hover('again = Next(n)')).includes('Previous slot ' + first.id + ' (Next)'));
        const tail = await hover('c = Left(n)');
        assert(tail.includes('Previous slot ' + second.id + ' (Next)'));
        assert(tail.includes('Completion required directly'));
        const other = await hover('Other(n)');
        assert(other.includes('ordered on another · groups left'));
        assert(other.includes('First in these groups'));
        assert.doesNotMatch(other, /Previous slot/);
        console.log('PASS grouped CLR receivers, scope rules, shared predecessors, separate tails and source selection');
    } finally {
        if (path.dirname(api.window.activeTextEditor?.document.uri.fsPath ?? '') === folder)
            await api.commands.executeCommand('workbench.action.closeActiveEditor');
        await fs.rm(folder, { recursive:true });
    }
}

module.exports = async function profile(api, until) {
    const root = path.resolve(__dirname, '../../..');
    const show = async file => api.window.showTextDocument(await api.workspace.openTextDocument(
        api.Uri.file(path.join(root,file))));
    const choose = id => api.commands.executeCommand('monadsharp.selectProfile',id);
    await api.commands.executeCommand('monadsharp.openCalculator');
    const calculator = api.window.activeTextEditor.document;
    assert.equal(calculator.fileName,path.join(root,'examples/apps/calculator.msf'));
    assert.equal((await choose('data')).profile,'data');
    await until(() => api.languages.getDiagnostics(calculator.uri).length);
    assert.equal(await api.commands.executeCommand('monadsharp.debugApp'),false);
    assert.equal((await choose('integer')).profile,'integer');
    await until(() => !api.languages.getDiagnostics(calculator.uri).length);
    assert.equal((await choose('auto')).selection,'auto');
    console.log('PASS calculator onboarding and profile debug guard');

    const bill = await api.window.showTextDocument(await api.workspace.openTextDocument(
        api.Uri.file(path.join(root,'examples/unified/Bill.gv'))),{preview:false});
    const source = bill.document;
    const at = source.positionAt(source.getText().indexOf('Cost('));
    const giveHover = async () => (await api.commands.executeCommand('vscode.executeHoverProvider',
        source.uri, at)).some(h => h.contents.some(c => /Give.*long.*Cost/.test(c.value ?? c)));
    await until(giveHover);
    assert.equal(api.languages.getDiagnostics(source.uri).length, 0);
    const complete = await api.commands.executeCommand('vscode.executeCompletionItemProvider',source.uri,at);
    assert(complete.items.some(i=>i.label==='Narrow'));
    assert(!complete.items.some(i=>i.label==='ReadText'));
    assert.equal((await choose('integer')).profile,'integer');
    await until(() => api.languages.getDiagnostics(source.uri).length);
    assert.equal((await choose('auto')).profile,'give');
    await until(giveHover);
    assert.equal(await api.commands.executeCommand('monadsharp.debugApp'),false);
    const answer = await api.commands.executeCommand('monadsharp.runGive',{input:'12'});
    assert.equal(JSON.parse(answer),'3000');
    await require('./giveReplay.cjs').host(api, until);
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    const header = await show('examples/unified/Bill.gv.json');
    const first = header.document.positionAt(header.document.getText().indexOf('Bill.gv'));
    await header.edit(edit => edit.insert(first,'Wrong'));
    await until(() => api.languages.getDiagnostics(source.uri).some(d => d.code === 'GVEDITOR'));
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    await until(() => !api.languages.getDiagnostics(source.uri).length);
    console.log('PASS Give v3 binder, override, project edits, debugger guard and real CLI result 3000');

    await dialogue(api, until, await show('Experiments/Dialogue/Rules/Conversation.msf'));
    await grouped(api, until, root);
    const rule = await show('Experiments/TypesPilot/Rules/Route.msf');
    const charge = rule.document.positionAt(rule.document.getText().indexOf('Charge(currency') + 1);
    await until(async () => {
        const hovers = await api.commands.executeCommand('vscode.executeHoverProvider', rule.document.uri, charge);
        return hovers.some(h => h.contents.some(c => (c.value ?? c).includes('Func<string, int, string>')));
    });
    assert.equal(api.languages.getDiagnostics(rule.document.uri).length, 0);
    const badArg = rule.document.positionAt(rule.document.getText().indexOf('minorUnits);'));
    await rule.edit(edit => edit.replace(new api.Range(badArg,badArg.translate(0,10)), 'currency'));
    await until(() => api.languages.getDiagnostics(rule.document.uri).some(d => d.code === 'MS5108'));
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    console.log('PASS library CLR signature hover, valid library and wrong callback argument');
    const cache = (await show('Experiments/HealthPilot/Rules/Cache.msf')).document;
    const use = cache.positionAt(cache.getText().indexOf('Duration(') + 1);
    const target = api.Uri.file(path.join(root,'Experiments/HealthPilot/Rules/Status.msf'));
    const resolves = async () => (await api.commands.executeCommand('vscode.executeDefinitionProvider',
        cache.uri, use)).some(loc => loc.uri?.fsPath === target.fsPath);
    await until(resolves);
    const status = await api.window.showTextDocument(await api.workspace.openTextDocument(target), {preview:false});
    const name = status.document.positionAt(status.document.getText().indexOf('Duration('));
    await status.edit(edit => edit.insert(name, 'Wrong'));
    await until(() => api.languages.getDiagnostics(cache.uri).some(d =>
        d.source === 'MonadSharp Library' && d.range.contains(use)));
    assert(!await resolves());
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    await until(resolves);
    assert.equal(api.languages.getDiagnostics(cache.uri).length, 0);
    console.log('PASS cross-file definition, unsaved sibling diagnostic and recovery');
    const sort = await show('Experiments/Text/examples/sort.msf');
    await until(async () => {
        const pos = sort.document.positionAt(sort.document.getText().indexOf('Distinct') + 1);
        const hovers = await api.commands.executeCommand('vscode.executeHoverProvider', sort.document.uri, pos);
        return hovers.length;
    });
    assert.equal((await choose('text')).profile,'text');
    const result = await api.commands.executeCommand('monadsharp.runText', { input:' 🌊 \r\nz\na\nz ' });
    assert.equal(result, 'a\nz\n🌊');
    assert.equal(api.window.activeTextEditor.document.getText(), result);
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    console.log('PASS editor text compilation and Unicode result');

    await show('Experiments/Data/examples/postage.msf');
    const postage = await api.commands.executeCommand('monadsharp.runText', { input:'Oslo\n Lima\nOslo\n' });
    assert.equal(postage, '43');
    assert.equal(api.window.activeTextEditor.document.getText(), postage);
    await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    const quote = await show('Experiments/Data/examples/quote.msf');
    assert.equal((await choose('data')).profile,'data');
    const inspect = input => api.commands.executeCommand('monadsharp.inspectData', { input });
    const start = quote.document.positionAt(quote.document.getText().indexOf('ReadText') + 1);
    quote.selection = new api.Selection(start, start);
    const why = await api.commands.executeCommand('monadsharp.explainData');
    assert.equal(why.graph.nodes[why.selected - 1].demand, 'possible');
    await show('Experiments/Data/examples/quote.msf');
    const deferred = await inspect('4');
    assert.equal(deferred.result, '48');
    assert(!deferred.events.some(e => e.kind === 'start' && e.id === why.selected));
    await show('Experiments/Data/examples/quote.msf');
    const retail = await api.commands.executeCommand('monadsharp.inspectData', {input:'4', demand:'prefetch'});
    assert.equal(retail.result, '48');
    const order = retail.events.map(e => e.kind);
    assert(order.includes('cancel-request') && order.indexOf('publish') < order.indexOf('cancel-request'));
    assert.equal(order.at(-1), 'drain');
    assert.equal(retail.events.at(-1).live, 0);
    await api.commands.executeCommand('monadsharp.dataTrace.back');
    await until(() => quote.document.getText(quote.selection).includes('ReadText(input.rate)'));
    await api.commands.executeCommand('monadsharp.dataTrace.forward');
    await until(() => quote.document.getText(quote.selection).includes('if (units < 10)'));
    const failed = await inspect('oops');
    assert.equal(failed.success, false);
    assert(failed.events.some(e => e.kind === 'failed'));
    assert(!failed.events.some(e => e.kind === 'publish'));
    console.log('PASS mixed graph run, cancellation, recorded source navigation and failed trace');

    const core = path.join(root, 'Experiments/Bcl/Core.msf');
    const original = path.join(root, 'Experiments/Bcl/sample/brightness.msf');
    const generated = path.join(root, 'tmp/editor-debug/brightness.msf');
    await show('tmp/editor-debug/brightness.msf');
    const stop = [];
    let session, ended = false;
    const tracker = api.debug.registerDebugAdapterTrackerFactory('monadsharp', {
        createDebugAdapterTracker(s) {
            session = s;
            return { onDidSendMessage(m) {
                if (m.event === 'stopped') stop.push(m.body);
                if (m.event === 'terminated') ended = true;
            }};
        }
    });
    const bp = new api.SourceBreakpoint(new api.Location(api.Uri.file(core), new api.Position(4,0)));
    api.debug.addBreakpoints([bp]);
    try {
        assert(await api.debug.startDebugging(undefined, {type:'monadsharp', name:'Inspect original library',
            request:'launch', program:generated, stopOnEntry:false}));
        const entry = await until(() => stop[0]);
        assert.equal(entry.reason, 'breakpoint');
        const threadId = entry.threadId;
        const frames = (await session.customRequest('stackTrace', {threadId})).stackFrames;
        assert.equal(frames[0].source.path, core);
        assert.equal(frames[0].line, 5);
        assert.equal(frames.at(-1).source.path, original);
        assert.equal(frames.at(-1).line, 8);
        assert.equal(frames.at(-1).column, 16);
        api.debug.removeBreakpoints([bp]);
        await session.customRequest('setBreakpoints', {source:{path:core},breakpoints:[]});
        await session.customRequest('continue',{threadId});
        await until(() => ended);
        console.log('PASS original Core.msf breakpoint, caller source and UTF-16 column');
    } finally {
        api.debug.removeBreakpoints([bp]);
        if (session && !ended) await api.debug.stopDebugging(session);
        tracker.dispose();
    }
};
