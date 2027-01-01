// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const fs = require('node:fs');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
const read = name => fs.readFileSync(path.join(__dirname, '../../Dialogue/Rules', name), 'utf8');
const dialogue = JSON.parse(read('Dialogue.msproj.json'));
const conversation = read('Conversation.msf');
const uri = 'untitled:Conversation.msf';

function terminal(call, name, previous) {
    assert.equal(call.name, name);
    assert.equal(call.effect, 'ordered');
    assert.equal(call.resource, 'terminal');
    assert.equal(call.previous, previous);
}
function ordinary(call) {
    assert.ok(!('resource' in call));
    assert.ok(!('previous' in call));
}

async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    session.onNotification('textDocument/publishDiagnostics', () => {});
    session.listen();
    let version = 1;
    const explain = (project = dialogue, sources) => session.sendRequest('monadsharp/explainLibrary',
        { textDocument: { uri, version }, manifest: JSON.stringify(project), sources });
    const edit = text => session.sendNotification('textDocument/didChange',
        { textDocument: { uri, version: ++version }, contentChanges: [{ text }] });
    try {
        await session.sendRequest('initialize', { capabilities: {} });
        await session.sendNotification('initialized', {});
        await session.sendNotification('textDocument/didOpen', {
            textDocument: { uri, version, languageId: 'monadsharp', text: conversation }
        });
        const result = await explain();
        assert.deepEqual(result.diagnostics, []);
        assert.equal(result.complete, true);
        assert.deepEqual(result.imports, dialogue.clrImports.map(i => ({
            ...i, signature: i.name === 'WriteLine' ? 'Func<string, CancellationToken, Task<int>>'
                : 'Func<string, CancellationToken, Task<string>>'
        })));
        const [meet, pause] = result.exports;
        assert.equal(meet.name, 'Meet');
        assert.equal(meet.isAsync, true);
        assert.deepEqual(meet.roots, [13, 14]); // returned message plus unused final write
        const [askName, name, askCity, city, greeting, shown] = meet.calls;
        terminal(askName, 'WriteLine', null);
        terminal(name, 'ReadLine', askName.id);
        terminal(askCity, 'WriteLine', name.id);
        terminal(city, 'ReadLine', askCity.id);
        assert.equal(greeting.name, 'Greeting');
        ordinary(greeting);
        terminal(shown, 'WriteLine', city.id);
        assert.deepEqual(shown.after, []);
        assert.equal(shown.arguments[0].slot, meet.roots[0]);
        assert.equal(shown.id, meet.roots[1]);
        assert.equal(pause.name, 'Pause');
        assert.equal(pause.isAsync, true); // no read effect is needed to make this async
        assert.deepEqual(pause.roots, [7, 6]);
        terminal(pause.calls[0], 'WriteLine', null);
        terminal(pause.calls[1], 'ReadLine', pause.calls[0].id);
        terminal(pause.calls[2], 'WriteLine', pause.calls[1].id);

        // Rebinding the same buffer with only reads must preserve the old wire shape.
        const reads = dialogue.clrImports.map(({ resource, ...i }) => ({ ...i, effect: 'read' }));
        const unordered = await explain({ ...dialogue, clrImports: reads });
        assert.deepEqual(unordered.diagnostics, []);
        for (const i of unordered.imports) ordinary(i);
        for (const fn of unordered.exports) {
            assert.ok(!('roots' in fn));
            fn.calls.forEach(ordinary);
        }
        for (const invalid of [{ resource: undefined }, { resource: null }, { resource: 'bad.name' },
            { effect: 'pure' }, { effect: 'read' }]) {
            const rejected = await explain({ ...dialogue, clrImports: [{ ...dialogue.clrImports[0], ...invalid }] });
            assert.equal(rejected.complete, false);
            assert.deepEqual(rejected.exports, []);
            assert.equal(rejected.diagnostics[0].target, 'manifest');
            assert.equal(rejected.diagnostics[0].range, null);
        }
        assert.deepEqual(await explain(), result);

        // Both branch sites stay on the terminal chain even though one is skipped.
        // A different resource gets its own root. A returned last step appears only once.
        const source = [
            'text Dispatch(int flag, text key){',
            '  var shown=WriteLine(key); var value=Pick(flag,key);',
            '  var record=Log(key,flag); var last=ReadLine(key); return last;',
            '}',
            'text Inspect(text key){var x=Greeting(key); return x;}'
        ].join('\r\n');
        const helper = 'text Pick(int flag,text key){if (flag) { var answer=ReadLine(key); return answer; } ' +
            'else { var shown=WriteLine(key); return key; }}';
        const project = { ...dialogue, sources: ['Conversation.msf', 'Pick.msf'], exports: ['Dispatch', 'Inspect'],
            clrImports: [...dialogue.clrImports, { name: 'Log', effect: 'ordered', resource: 'audit',
                input: 'text', secondInput: 'int', output: 'int' }] };
        await edit(source);
        const snapshots = text => [{ path: 'Conversation.msf', uri, version, text: source },
            { path: 'Pick.msf', uri: 'untitled:Pick.msf', version: null, text }];
        const mixed = await explain(project, snapshots(helper));
        assert.deepEqual(mixed.diagnostics, []);
        assert.equal(mixed.imports.at(-1).signature, 'Func<string, int, CancellationToken, Task<int>>');
        const [dispatch, inspect] = mixed.exports;
        const [before, yes, no, audit, last] = dispatch.calls;
        terminal(before, 'WriteLine', null);
        terminal(yes, 'ReadLine', before.id);
        terminal(no, 'WriteLine', yes.id);
        assert.deepEqual(yes.guards, [1]);
        assert.deepEqual(no.guards, [-1]);
        assert.equal(yes.uri, 'untitled:Pick.msf');
        assert.equal(yes.callSites[0].uri, uri);
        assert.equal(helper.slice(no.span.start, no.span.end), 'WriteLine(key)');
        assert.equal(audit.resource, 'audit');
        assert.equal(audit.previous, null);
        terminal(last, 'ReadLine', no.id);
        assert.deepEqual(dispatch.roots, [last.id, audit.id]);
        assert.ok(!('roots' in inspect));
        ordinary(inspect.calls[0]);

        const broken = helper.replace('WriteLine(key)', 'WriteLine(flag)');
        const failed = await explain(project, snapshots(broken));
        assert.equal(failed.complete, false);
        assert.deepEqual(failed.exports, []);
        const issue = failed.diagnostics.find(d => d.code === 'MS5108');
        assert.equal(issue.uri, 'untitled:Pick.msf');
        assert.equal(broken.slice(issue.span.start, issue.span.end), 'flag');
        assert.deepEqual(await explain(project, snapshots(helper)), mixed);

        // Serial success gates are distinct from same-resource predecessors.
        await edit('serial int Record(text key,int n){var shown=WriteLine(key); ' +
            'var logged=Log(key,n); var again=WriteLine(key); return again;}');
        const serial = await explain({ ...project, sources: dialogue.sources, exports: ['Record'] });
        assert.deepEqual(serial.diagnostics, []);
        const [first, other, final] = serial.exports[0].calls;
        terminal(first, 'WriteLine', null);
        assert.equal(other.previous, null);
        assert.ok(other.after.includes(first.id));
        terminal(final, 'WriteLine', first.id);
        assert.ok(final.after.includes(other.id));
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}
const timeout = setTimeout(() => { console.error('Ordered library protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS Dialogue roots, ordered resources, guarded predecessors and diagnostics'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
