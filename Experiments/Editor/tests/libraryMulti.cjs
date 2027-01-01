// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
const active = {
    path: 'api/Quote.msf', uri: 'untitled:Quote.msf', version: 7,
    text: '// 😀\r\ntext Quote(text key, int n){\r\n' +
        '  var a=Outer(key,n); var b=Outer(key,n); var both=Concat(a,b); return both;\r\n} // end'
};
const outer = {
    path: 'Outer.msf', uri: 'file:///missing/Outer.msf', version: null,
    text: 'text Outer(text x,int n){ /* λ 😀 */ var t=Inner(x,n); return t; }\r'
};
const inner = {
    path: 'lib/Inner.msf', uri: 'file:///missing/lib/Inner.msf', version: 5,
    text: '// unresolved on disk\rtext Inner(text key,int n){ /* 😀 */ var t=Fetch(key,n); return t; }'
};
const project = {
    assembly: 'Shipping', type: 'Shipping.Api', exports: ['Quote'],
    sources: [outer.path, active.path, inner.path],
    clrImports: [{ name: 'Fetch', input: 'text', secondInput: 'int', output: 'text', effect: 'read' }]
};

function position(text, offset) {
    const lines = text.slice(0, offset).split(/\r\n|\r|\n/);
    return { line: lines.length - 1, character: lines.at(-1).length };
}
function location(site, file, token, start = file.text.indexOf(token)) {
    const end = start + token.length;
    assert.equal(site.uri, file.uri);
    assert.ok(start >= 0);
    assert.equal(file.text.slice(start, end), token);
    assert.deepEqual(site.span, { start, length: token.length, end });
    assert.deepEqual(site.range, { start: position(file.text, start), end: position(file.text, end) });
}
function invalid(result) {
    assert.equal(result.complete, false);
    assert.ok(result.diagnostics.length);
    assert.deepEqual(result.exports, []);
    assert.deepEqual(result.definitions, []);
}

async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = [];
    session.onNotification('textDocument/publishDiagnostics', p => updates.push(p));
    session.listen();
    const textDocument = { uri: active.uri, version: active.version };
    const explain = (sources = [inner, active, outer], overrides = {}) =>
        session.sendRequest('monadsharp/explainLibrary', {
            textDocument, sources, manifest: JSON.stringify({ ...project, ...overrides })
        });
    try {
        await session.sendRequest('initialize', { capabilities: {} });
        await session.sendNotification('initialized', {});
        await session.sendNotification('textDocument/didOpen', {
            textDocument: { ...textDocument, languageId: 'monadsharp', text: active.text }
        });

        // Supplied order differs from the manifest. No actual file exists at these URIs.
        const result = await explain();
        assert.deepEqual(result.diagnostics, []);
        assert.equal(result.complete, true);
        assert.equal(result.uri, active.uri);
        assert.equal(result.version, active.version);
        assert.deepEqual(result.sources, [outer, active, inner].map(({ path, uri, version }) => ({ path, uri, version })));
        const [quote] = result.exports;
        location(quote, active, 'Quote');
        assert.equal(quote.calls.length, 2);
        for (const [index, call] of quote.calls.entries()) {
            location(call, inner, 'Fetch(key,n)');
            assert.deepEqual(call.callSites.map(s => s.name), ['Outer', 'Inner']);
            location(call.callSites[0], active, 'Outer(key,n)',
                index ? active.text.lastIndexOf('Outer') : active.text.indexOf('Outer'));
            location(call.callSites[1], outer, 'Inner(x,n)');
            location(call.arguments[0], inner, 'key', call.span.start + 6);
            location(call.arguments[1], inner, 'n', call.span.start + 10);
        }
        // The one lexical use of Inner expands twice. Provider and builtin names are excluded.
        assert.deepEqual(result.definitions.map(d => d.name), ['Outer', 'Quote', 'Inner']);
        const [a, b, c] = result.definitions;
        location(a, outer, 'Outer');
        location(b, active, 'Quote');
        location(c, inner, 'Inner');
        assert.equal(a.uses.length, 2);
        location(a.uses[0], active, 'Outer');
        location(a.uses[1], active, 'Outer', active.text.lastIndexOf('Outer'));
        assert.deepEqual(b.uses, []);
        assert.equal(c.uses.length, 1);
        location(c.uses[0], outer, 'Inner');

        // An unsaved dependent edit invalidates the binding even at the same active version.
        const wrong = { ...inner, version: 6, text: inner.text.replace('Fetch(key,n)', 'Fetch(key,key)') };
        const failed = await explain([active, wrong, outer]);
        invalid(failed);
        assert.deepEqual(failed.imports, result.imports);
        location(failed.diagnostics.find(d => d.code === 'MS5108'), wrong, 'key', wrong.text.lastIndexOf('key'));
        const fixed = { ...inner, version: 7, text: '// edited\r\n' + inner.text };
        const moved = await explain([outer, fixed, active]);
        assert.equal(moved.complete, true);
        assert.equal(moved.sources[2].version, 7);
        location(moved.exports[0].calls[0], fixed, 'Fetch(key,n)');
        location(moved.definitions[2], fixed, 'Inner');

        // An unterminated comment cannot consume another file, and EOF stays local.
        const broken = { ...outer, text: outer.text + '/*' };
        const partial = { ...inner, text: 'text Inner(' };
        const syntax = await explain([partial, active, broken]);
        invalid(syntax);
        location(syntax.diagnostics.find(d => d.uri === broken.uri), broken, '/*', broken.text.length - 2);
        location(syntax.diagnostics.find(d => d.uri === partial.uri), partial, '', partial.text.length);
        assert.ok(!syntax.diagnostics.some(d => d.uri === active.uri));
        assert.deepEqual(await explain(), result);

        for (const bad of [null, {}, [], [active, outer], [active, outer, inner, inner],
            [inner, outer, { ...active, uri: 'untitled:other' }],
            [active, outer, { ...inner, path: 'lib/inner.msf' }],
            [active, outer, { ...inner, path: outer.path }],
            [active, outer, { ...inner, uri: outer.uri }],
            [active, outer, { ...inner, version: undefined }],
            [active, outer, { ...inner, text: null }],
            [active, outer, { ...inner, text: ' '.repeat(1024 * 1024) }]])
            await assert.rejects(explain(bad), e => e.code === -32602);
        for (const changed of [{ version: 6 }, { version: null }, { text: active.text + ' ' }])
            await assert.rejects(explain([inner, outer, { ...active, ...changed }]), e => e.code === -32801);
        for (const overrides of [{ imports: ['extra.msproj.json'] },
            { sources: [active.path, inner.path, inner.path] }, { sources: ['../outside.msf'] }]) {
            const rejected = await explain(undefined, overrides);
            invalid(rejected);
            assert.equal(rejected.diagnostics[0].target, 'manifest');
            assert.equal(rejected.diagnostics[0].range, null);
        }

        // An inlined callback repeats its URI at every argument location.
        const wide = { ...inner, uri: 'untitled:' + 'x'.repeat(65536), text:
            'text Inner(text key,int n){' + Array.from({ length: 48 }, (_, i) =>
                'var t' + i + '=Fetch(key,n);').join('') + 'return t0;}' };
        await assert.rejects(explain([active, outer, wide]), e =>
            e.code === -32602 && e.message.includes('location URIs'));
        assert.deepEqual(await explain(), result);

        // Explicit snapshots work for one file. Omission retains the original response shape.
        const single = { ...active, version: 8, text: 'int Identity(int n){return n;}' };
        textDocument.version = single.version;
        await session.sendNotification('textDocument/didChange', { textDocument, contentChanges: [{ text: single.text }] });
        await assert.rejects(explain(), e => e.code === -32801);
        const one = { sources: [single.path], exports: ['Identity'], clrImports: [] };
        const explicit = await explain([single], one);
        location(explicit.definitions[0], single, 'Identity');
        const old = await session.sendRequest('monadsharp/explainLibrary', {
            textDocument, manifest: JSON.stringify({ ...project, ...one })
        });
        assert.equal(old.complete, true);
        for (const key of ['definitions', 'sources']) assert.ok(!(key in old));
        assert.ok(!('uri' in old.exports[0]) && !('site' in old.exports[0]));
        assert.deepEqual(updates.map(p => p.version), [7, 8]);
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}
const timeout = setTimeout(() => { console.error('Multi-source library protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS library snapshots, file-local spans, cross-file definitions, edits and recovery'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
