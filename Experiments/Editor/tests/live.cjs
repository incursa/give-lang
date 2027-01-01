// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const { activeLines, hostOptions } = require('../client/debug');

function unit() {
    assert.deepEqual(hostOptions({record:true}), ['--record']);
    assert.deepEqual(hostOptions({inputs:{number:10},maxReads:2,fail:'remote'}),
        ['number=10','--max-reads','2','--fail','remote']);
    for (const config of [{inputs:{a:NaN}}, {inputs:{a:2147483648}}, {inputs:{'--fail':0}},
        {maxReads:0}, {maxReads:257}, {ignoreCancel:5}]) assert.throws(() => hostOptions(config));
    const program = { sites: { a:{line:5,callLines:[1]}, b:{line:5,callLines:[2]} } };
    const events = [{id:'a',kind:'start'}, {id:'b',kind:'start'}, {id:'a',kind:'cancel-request'},
        {id:'a',kind:'canceled'}, {id:'b',kind:'ok'}];
    const { rows } = require('../client/executionTree');
    const empty = { guards:[], success:[], inputs:[], order:[] };
    program.graph = { nodes: [{ ...empty,id:'a' }, { ...empty,id:'b',inputs:['a'] }] };
    for (const site of Object.values(program.sites)) site.calls = ['main'];
    const view = rows(program, events, 1);
    assert.equal(view.find(r => r.label === 'In progress').children.length, 2);
    assert.equal(view.find(r => r.label === 'Dependencies').children[0].index, 0);
    assert.equal(view.find(r => r.label === 'Recorded events').children.length, 2);
    assert.equal(view.find(r => r.label === 'Return to live pause').index, 4);
    assert.deepEqual(activeLines(program,events,2).get(5),['a','b']);
    assert.deepEqual(activeLines(program,events,3).get(5),['b']);
    assert.equal(activeLines(program,events,4).size,0);
    assert.deepEqual(activeLines(program,events,0).get(5),['a']);
}

async function intelligence(api, until) {
    const doc = await api.workspace.openTextDocument({language:'monadsharp',
        content:'int main(){var seed=1;var n=add(seed, '});
    await api.window.showTextDocument(doc);
    await api.commands.executeCommand('monadsharp.selectProfile','integer');
    try {
        const end = doc.positionAt(doc.getText().length);
        const use = doc.positionAt(doc.getText().lastIndexOf('seed'));
        const query = (name, ...args) => api.commands.executeCommand('vscode.execute' + name + 'Provider',doc.uri,...args);
        await until(() => api.languages.getDiagnostics(doc.uri).length);
        assert.ok(api.languages.getDiagnostics(doc.uri).every(d => d.range.start.isEqual(end)));
        const list = await query('CompletionItem',end);
        assert(list.items.some(item => (item.label.label ?? item.label) === 'seed'));
        const help = await query('SignatureHelp',end);
        assert.match(help.signatures[0].label,/add\(/);
        assert.equal(help.activeParameter,1);
        assert((await query('Hover',use)).length);
        assert.equal((await query('Definition',use)).length,1);
        assert.equal((await query('Reference',use)).length,2);
        const outline = await query('DocumentSymbol');
        assert(outline.some(x => x.name === 'main' && x.children.some(y => y.name === 'seed')));
        console.log('PASS VS Code partial input, diagnostics, completion, signature, hover, definition, references and outline');
    } finally {
        await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    }
}

async function debug(api, until) {
    const file = path.resolve(__dirname,'../../../examples/apps/trip.msf');
    const doc = await api.workspace.openTextDocument(api.Uri.file(file));
    await api.window.showTextDocument(doc);
    for (const [name, names] of [['input.', ['car','flight','hotel']], ['output.', ['total']]]) {
        const at = doc.positionAt(doc.getText().indexOf(name) + name.length);
        const choices = await api.commands.executeCommand('vscode.executeCompletionItemProvider',doc.uri,at);
        assert.deepEqual(choices.items.filter(i => i.detail?.startsWith('Host ')).map(i => i.label).sort(), names);
    }
    const stops = [];
    let session, ended = false;
    const tracker = api.debug.registerDebugAdapterTrackerFactory('monadsharp', {
        createDebugAdapterTracker(s) {
            session = s;
            return { onDidSendMessage(message) {
                if (message.event === 'stopped') stops.push(message.body);
                if (message.event === 'terminated') ended = true;
                if (message.type === 'response' && !message.success) console.error(message.message);
            }};
        }
    });
    const bp = new api.SourceBreakpoint(new api.Location(doc.uri,new api.Position(3,0)));
    api.debug.addBreakpoints([bp]);
    try {
        assert(await api.commands.executeCommand('monadsharp.debugApp'));
        async function inspect(i, fn, callLine, count) {
            const stop = await until(() => stops[i]);
            const threadId = stop.threadId;
            const { stackFrames } = await session.customRequest('stackTrace', {threadId});
            assert.equal(stackFrames[0].name, fn);
            assert.equal(stackFrames[1].line, callLine);
            const { scopes } = await session.customRequest('scopes', {frameId:stackFrames[0].id});
            const ref = scopes.find(s => s.name === 'Active reads').variablesReference;
            const reads = await session.customRequest('variables', {variablesReference:ref});
            assert.equal(reads.variables.length,count);
            return threadId;
        }
        const threadId = await inspect(0,'FlightPrice',2,1);
        await session.customRequest('stepIn',{threadId});
        await inspect(1,'HotelPrice',3,2);
        await session.customRequest('stepBack',{threadId});
        await inspect(2,'FlightPrice',2,1);
        await session.customRequest('continue',{threadId});
        await inspect(3,'CarPrice',4,3);
        assert.equal(stops[3].reason,'breakpoint');
        await api.commands.executeCommand('monadsharp.selectEvent',session.id,0);
        await inspect(4,'FlightPrice',2,1);
        await api.commands.executeCommand('monadsharp.selectEvent',session.id,2);
        await inspect(5,'CarPrice',4,3);
        api.debug.removeBreakpoints([bp]);
        await session.customRequest('continue',{threadId});
        await until(() => ended);
        await until(() => api.debug.activeDebugSession?.id !== session.id);
        await api.window.showTextDocument(doc);
        stops.length = 0;
        ended = false;
        assert(await api.commands.executeCommand('monadsharp.recordApp'));
        const recordedThread = await inspect(0,'FlightPrice',2,1);
        assert.equal(session.configuration.record, true);
        await session.customRequest('continue',{threadId:recordedThread});
        await until(() => ended);
        console.log('PASS VS Code record and inspect');
        console.log('PASS VS Code debugger launch, source breakpoint, live stack, simultaneous reads, forward, reverse and drain');
    } finally {
        api.debug.removeBreakpoints([bp]);
        if (session && !ended) await api.debug.stopDebugging(session);
        tracker.dispose();
    }
}

module.exports = { intelligence, debug };
unit();
