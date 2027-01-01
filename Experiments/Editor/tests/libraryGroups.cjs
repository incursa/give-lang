// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
const uri = 'untitled:Pairs.msf';
const ordered = (name, groups, resource = 'pair') =>
    ({ name, input: 'int', output: 'int', effect: 'ordered', resource, groups });
const imports = [
    ordered('Left', ['left']), ordered('Right', ['right']),
    { ...ordered('Both', ['right', 'left']), secondInput: 'int' },
    ordered('Other', ['left'], 'other'), ordered('Write', undefined, 'terminal'),
    { name: 'Load', input: 'int', output: 'int', effect: 'read' }
];
const manifest = {
    assembly: 'Pairs', type: 'Pairs.Api', exports: ['Split', 'Legacy'],
    sources: ['Pairs.msf'], clrImports: imports
};
const source = [
    'int Split(int x) {',
    '    var a=Left(x); var b=Right(x); var join=Both(x,x);',
    '    var other=Other(x); var join2=Both(x,x);',
    '    var c=Left(x); var d=Right(x);',
    '    var writeOne=Write(x); var loaded=Load(x); var writeTwo=Write(x);',
    '    return x;',
    '}',
    'int Legacy(int x) { var written=Write(x); return written; }'
].join('\r\n');

function grouped(call, name, predecessors) {
    const contract = imports.find(i => i.name === name);
    assert.equal(call.name, name);
    assert.equal(call.effect, 'ordered');
    assert.equal(call.resource, contract.resource);
    assert.deepEqual(call.groups, contract.groups);
    assert.equal(call.previous, null);
    assert.deepEqual(call.predecessors, predecessors);
}
function ungrouped(item) {
    assert.ok(!('groups' in item));
    assert.ok(!('predecessors' in item));
}

async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    session.onNotification('textDocument/publishDiagnostics', () => {});
    session.listen();
    let version = 1;
    const explain = (overrides = {}, sources, revision = version) =>
        session.sendRequest('monadsharp/explainLibrary', {
            textDocument: { uri, version: revision }, manifest: JSON.stringify({ ...manifest, ...overrides }), sources
        });
    const edit = text => session.sendNotification('textDocument/didChange',
        { textDocument: { uri, version: ++version }, contentChanges: [{ text }] });
    try {
        await session.sendRequest('initialize', { capabilities: {} });
        await session.sendNotification('initialized', {});
        await session.sendNotification('textDocument/didOpen', {
            textDocument: { uri, version, languageId: 'monadsharp', text: source }
        });
        const result = await explain();
        assert.deepEqual(result.diagnostics, []);
        assert.equal(result.complete, true);
        assert.equal(result.version, version);
        const unary = 'Func<int, CancellationToken, Task<int>>';
        assert.equal(result.imports[0].signature, 'ResourceMethod<' + unary + '>');
        assert.equal(result.imports[2].signature, 'ResourceMethod<Func<int, int, CancellationToken, Task<int>>>');
        assert.deepEqual(result.imports[2].groups, ['right', 'left']);
        for (const plain of result.imports.slice(4)) {
            ungrouped(plain);
            assert.equal(plain.signature, unary);
        }
        const [split, legacy] = result.exports;
        const [a, b, join, other, join2, c, d, first, loaded, last] = split.calls;
        assert.equal(split.isAsync, true);
        grouped(a, 'Left', []);
        grouped(b, 'Right', []);
        grouped(join, 'Both', [a.id, b.id]); // slot order despite reversed declaration
        grouped(other, 'Other', []); // same group name on another receiver
        grouped(join2, 'Both', [join.id]); // one predecessor for two group tails
        grouped(c, 'Left', [join2.id]);
        grouped(d, 'Right', [join2.id]);
        for (const item of [first, loaded, last, ...legacy.calls]) ungrouped(item);
        assert.equal(first.previous, null);
        assert.equal(last.previous, first.id);
        assert.ok(!('previous' in loaded));
        assert.deepEqual(split.roots, [1, other.id, c.id, d.id, last.id]);
        assert.deepEqual(legacy.roots, [legacy.calls[0].id]);

        // Removing all groups at the same active version restores v1's single chain.
        const plain = imports.map(({ groups, ...i }) => i);
        const old = await explain({ clrImports: plain });
        assert.deepEqual(old.diagnostics, []);
        old.imports.forEach(ungrouped);
        for (const fn of old.exports) fn.calls.forEach(ungrouped);
        assert.equal(old.exports[0].calls[1].previous, a.id);
        assert.deepEqual(old.exports[0].roots, [1, other.id, d.id, last.id]);
        assert.deepEqual(old.exports[1], legacy);

        const sixteen = Array.from({ length: 16 }, (_, i) => 'g' + i);
        sixteen[0] = 'x'.repeat(200);
        const limit = await explain({ clrImports: [{ ...imports[0], groups: sixteen }, ...imports.slice(1)] });
        assert.deepEqual(limit.diagnostics, []);
        assert.deepEqual(limit.exports[0].calls[0].groups, sixteen);
        for (const change of [
            { groups: [] }, { groups: null }, { groups: 'left' }, { groups: ['left', 'left'] },
            { groups: [...sixteen, 'more'] }, { groups: ['x'.repeat(201)] },
            { groups: ['9bad'] }, { groups: ['a.b'] }, { groups: ['λ'] }, { groups: [null] },
            { resource: undefined }, { groups: undefined }, // latter mixes ungrouped Left with grouped Right
            { effect: 'read', resource: undefined }, { effect: 'pure', resource: undefined }
        ]) {
            const rejected = await explain({ clrImports: [{ ...imports[0], ...change }, ...imports.slice(1)] });
            assert.equal(rejected.complete, false, JSON.stringify(change));
            assert.deepEqual(rejected.exports, []);
            assert.deepEqual(rejected.imports, []);
            assert.equal(rejected.diagnostics[0].target, 'manifest');
            assert.equal(rejected.diagnostics[0].range, null);
        }
        assert.deepEqual(await explain(), result);

        // Static predecessors cross file boundaries and include skipped branch tails.
        const main = 'int Choose(int flag,int x){var before=Both(x,x); var p=Pick(flag,x); ' +
            'var end=Both(x,x); return end;}';
        const helper = 'int Pick(int flag,int x){if (flag) {var a=Left(x); return a;} ' +
            'else {var b=Right(x); return b;}}';
        await edit(main);
        const project = { exports: ['Choose'], sources: ['Pairs.msf', 'Pick.msf'] };
        const snapshots = text => [
            { path: 'Pairs.msf', uri, version, text: main },
            { path: 'Pick.msf', uri: 'untitled:Pick.msf', version: null, text }
        ];
        await assert.rejects(explain(project, snapshots(helper), version - 1), e => e.code === -32801);
        const chosen = await explain(project, snapshots(helper));
        assert.deepEqual(chosen.diagnostics, []);
        const [choose] = chosen.exports;
        const [before, yes, no, end] = choose.calls;
        grouped(before, 'Both', []);
        grouped(yes, 'Left', [before.id]);
        grouped(no, 'Right', [before.id]);
        grouped(end, 'Both', [yes.id, no.id]);
        assert.deepEqual(yes.guards, [1]);
        assert.deepEqual(no.guards, [-1]);
        assert.deepEqual(end.after, []);
        assert.deepEqual(choose.roots, [end.id]);
        assert.equal(yes.uri, 'untitled:Pick.msf');
        assert.equal(yes.callSites[0].uri, uri);
        assert.equal(helper.slice(yes.span.start, yes.span.end), 'Left(x)');

        const bad = await explain(project, snapshots(helper.replace('Right(x)', 'Right(missing)')));
        assert.equal(bad.complete, false);
        assert.equal(bad.diagnostics[0].uri, 'untitled:Pick.msf');
        assert.deepEqual(bad.exports, []);
        assert.deepEqual(bad.imports, result.imports);
        assert.deepEqual(await explain(project, snapshots(helper)), chosen);
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}
const timeout = setTimeout(() => { console.error('Grouped library protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS grouped signatures, predecessor sets, resource tails, guards and v1 compatibility'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
