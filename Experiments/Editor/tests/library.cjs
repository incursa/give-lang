// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
const uri = 'untitled:Rates-λ.msf';
const source = [
    'text Price(text key, int count) {',
    '    var a = Outer(key, count); var b = Outer(key, count);',
    '    var both = Concat(a, b); return both;',
    '}',
    'text Outer(text key, int count) { var x = Inner(key, count); return x; }',
    'text Inner(text key, int n) { /* 😀 */ var rows = Fetch(key, n); var x = JoinLines(rows); return x; }',
    'int Size(bytes payload) { var n = Measure(payload); return n; }'
].join('\r\n');
const fetch = { name: 'Fetch', input: 'text', secondInput: 'int', output: 'lines', effect: 'read' };
const measure = { name: 'Measure', input: 'bytes', output: 'int', effect: 'pure' };
const unused = { name: 'Combine', input: 'lines', secondInput: 'bytes', output: 'bytes', effect: 'pure' };
const manifest = overrides => JSON.stringify({
    assembly: 'Shipping', type: 'Shipping.Quotes', sources: ['missing/Rates.msf'],
    exports: ['Size', 'Price'], clrImports: [fetch, measure, unused], ...overrides
});
function position(text, offset) {
    const lines = text.slice(0, offset).split(/\r\n|\r|\n/);
    return { line: lines.length - 1, character: lines.at(-1).length };
}
function location(item, fragment, start = source.indexOf(fragment)) {
    const end = start + fragment.length;
    assert.ok(start >= 0);
    assert.equal(source.slice(start, end), fragment);
    assert.deepEqual(item.span, { start, length: fragment.length, end });
    assert.deepEqual(item.range, { start: position(source, start), end: position(source, end) });
}

async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = [];
    session.onNotification('textDocument/publishDiagnostics', p => updates.push(p));
    session.listen();
    let version = 1;
    const explain = (raw = manifest(), v = version) => session.sendRequest('monadsharp/explainLibrary',
        { textDocument: { uri, version: v }, manifest: raw });
    const edit = text => session.sendNotification('textDocument/didChange',
        { textDocument: { uri, version: ++version }, contentChanges: [{ text }] });
    try {
        await session.sendRequest('initialize', { capabilities: {} });
        await session.sendNotification('initialized', {});
        await session.sendNotification('textDocument/didOpen',
            { textDocument: { uri, version, languageId: 'monadsharp', text: source } });
        const result = await explain();
        assert.equal(result.uri, uri);
        assert.equal(result.version, 1);
        assert.deepEqual(result.diagnostics, []);
        assert.equal(result.complete, true);
        assert.deepEqual(result.imports, [
            { ...fetch, signature: 'Func<string, int, CancellationToken, Task<string[]>>' },
            { ...measure, signature: 'Func<byte[], int>' },
            { ...unused, signature: 'Func<string[], byte[], byte[]>' }
        ]);
        assert.deepEqual(result.exports.map(e => e.name), ['Size', 'Price']);
        const [size, price] = result.exports;
        location(size, 'Size');
        location(price, 'Price');
        assert.equal(size.isAsync, false);
        assert.equal(price.isAsync, true);
        assert.deepEqual(size.imports, ['Measure']);
        assert.deepEqual(price.imports, ['Fetch']);
        assert.equal(price.returnKind, 'text');
        assert.deepEqual(price.parameters, [{ name: 'key', kind: 'text' }, { name: 'count', kind: 'int' }]);
        assert.equal(size.calls.length, 1);
        assert.deepEqual(size.calls[0].callSites, []);
        assert.equal(size.calls[0].effect, 'pure');
        location(size.calls[0], 'Measure(payload)');
        assert.equal(price.calls.length, 2);
        assert.notEqual(price.calls[0].id, price.calls[1].id);
        for (const [i, call] of price.calls.entries()) {
            assert.equal(call.name, 'Fetch');
            assert.equal(call.effect, 'read');
            location(call, 'Fetch(key, n)');
            assert.deepEqual(call.callSites.map(s => s.name), ['Outer', 'Inner']);
            const caller = 'Outer(key, count)';
            location(call.callSites[0], caller, i ? source.lastIndexOf(caller) : source.indexOf(caller));
            location(call.callSites[1], 'Inner(key, count)');
            assert.deepEqual(call.arguments.map(a => [a.index, a.slot, a.kind]), [[0, 1, 'text'], [1, 2, 'int']]);
            location(call.arguments[0], 'key', call.span.start + 6);
            location(call.arguments[1], 'n', call.span.start + 11);
        }

        // Rebind the same buffer from each supplied manifest. Never open its paths.
        assert.deepEqual(await explain('\uFEFF' + manifest()), result);
        const wrong = await explain(manifest({ clrImports: [{ ...fetch, secondInput: 'bytes' }, measure] }));
        assert.equal(wrong.complete, false);
        assert.deepEqual(wrong.exports, []);
        assert.equal(wrong.imports.length, 2);
        const mismatch = wrong.diagnostics.find(d => d.code === 'MS5108');
        assert.equal(mismatch.target, 'source');
        assert.deepEqual(mismatch.range, price.calls[0].arguments[1].range);
        const missing = await explain(manifest({ exports: ['Absent'] }));
        assert.ok(missing.diagnostics.some(d => d.code === 'MS5206'));
        for (const raw of ['{', 'null', manifest({ sources: ['a.msf', 'b.msf'] }),
            manifest({ imports: ['other.msproj.json'] }), manifest({ sources: ['../escape.msf'] }),
            manifest({ exports: ['Size', 'Size'] }), manifest({ clrImports: [{ ...fetch, secondInput: null }] }),
            manifest({ clrImports: [{ ...fetch, effect: 'READ' }] }), ' '.repeat(65536) + manifest()]) {
            const invalid = await explain(raw);
            assert.equal(invalid.complete, false);
            assert.deepEqual(invalid.exports, []);
            assert.deepEqual(invalid.imports, []);
            assert.equal(invalid.diagnostics[0].target, 'manifest');
            assert.equal(invalid.diagnostics[0].range, null);
            assert.ok(invalid.diagnostics[0].message);
        }
        for (const bad of [42, null, {}, []])
            await assert.rejects(explain(bad), e => e.code === -32602);
        await assert.rejects(session.sendRequest('monadsharp/explainLibrary', { textDocument: { uri, version } }),
            e => e.code === -32602);
        assert.deepEqual(await explain(), result);
        assert.equal(updates.length, 1);

        await edit(source + '\r\ntext Broken(');
        await assert.rejects(explain('{', 1), e => e.code === -32801);
        const partial = await explain();
        assert.equal(partial.version, 2);
        assert.equal(partial.complete, false);
        assert.deepEqual(partial.exports, []);
        assert.ok(partial.diagnostics.some(d => d.target === 'source' && d.code.startsWith('MS2') &&
            d.range.start.line === 7));
        await edit('int Identity(int x){return x;}');
        const minimal = await explain(manifest({ exports: ['Identity'], clrImports: undefined }));
        assert.deepEqual(minimal.diagnostics, []);
        assert.deepEqual(minimal.imports, []);
        assert.deepEqual(minimal.exports[0].calls, []);
        await edit('serial bytes Choose(int flag, bytes payload) { var n = Measure(payload); ' +
            'if (flag) { var x = Load(n); return x; } else { return payload; } }');
        const choice = await explain(manifest({ exports: ['Choose'], clrImports: [
            { name: 'Load', input: 'int', output: 'bytes', effect: 'read' }, measure
        ] }));
        assert.deepEqual(choice.diagnostics, []);
        assert.equal(choice.imports[0].signature, 'Func<int, CancellationToken, Task<byte[]>>');
        const [choose] = choice.exports;
        assert.deepEqual(choose.imports, ['Load', 'Measure']);
        assert.deepEqual(choose.calls.map(c => c.name), ['Measure', 'Load']);
        assert.deepEqual(choose.calls[1].guards, [1]);
        assert.ok(choose.calls[1].after.includes(choose.calls[0].id));
        assert.equal(choose.calls[1].arguments[0].slot, choose.calls[0].id);

        // Many exports can share one deeply expanded path. Refuse an oversized
        // response, then prove the same source can be previewed one export at a time.
        const names = Array.from({ length: 32 }, (_, i) => 'Size' + i);
        const wrappers = names.map(name => 'int ' + name + '(bytes b){var n=H0(b);return n;}');
        const helpers = Array.from({ length: 16 }, (_, i) =>
            'int H' + i + '(bytes b){var n=H' + (i + 1) + '(b);return n;}');
        const calls = Array.from({ length: 128 }, (_, i) => 'var n' + i + '=Measure(b);');
        await edit([...wrappers, ...helpers, 'int H16(bytes b){', ...calls, 'return n0;}'].join('\n'));
        await assert.rejects(explain(manifest({ exports: names })), e =>
            e.code === -32602 && e.message.includes('fewer exports'));
        const one = await explain(manifest({ exports: [names[0]] }));
        assert.deepEqual(one.diagnostics, []);
        assert.equal(one.exports[0].calls.length, 128);
        assert.equal(one.exports[0].calls[0].callSites.length, 17);
        await session.sendNotification('textDocument/didClose', { textDocument: { uri } });
        await assert.rejects(explain(), e => e.code === -32602);
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}

const timeout = setTimeout(() => { console.error('Library protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS library import signatures, expanded call paths, diagnostics and version checks'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
