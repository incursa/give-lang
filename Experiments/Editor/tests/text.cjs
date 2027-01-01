// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { EventEmitter, once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = new EventEmitter();
    session.onNotification('textDocument/publishDiagnostics', p => updates.emit('diagnostics', p));
    session.listen();
    const uri = 'untitled:text-λ.msf';
    let text, version = 0;
    async function edit(source) {
        text = source;
        const next = once(updates, 'diagnostics');
        const textDocument = { uri, version: ++version };
        if (version === 1)
            await session.sendNotification('textDocument/didOpen', {
                textDocument: { ...textDocument, languageId: 'monadsharp', text }
            });
        else await session.sendNotification('textDocument/didChange', { textDocument, contentChanges: [{ text }] });
        const [update] = await next;
        assert.equal(update.uri, uri);
        assert.equal(update.version, version);
        return update.diagnostics;
    }
    function at(fragment = '', delta = 0) {
        const index = fragment ? text.indexOf(fragment) : text.length;
        assert.ok(index >= 0, 'Missing ' + fragment);
        const lines = text.slice(0, index + delta).split(/\r\n|\r|\n/);
        return { line: lines.length - 1, character: lines.at(-1).length };
    }
    const request = (method, params = {}) => session.sendRequest(method, { textDocument: { uri, version }, ...params });
    const query = (name, position = at(), params = {}) => request('textDocument/' + name, { position, ...params });
    const references = (position, includeDeclaration) => query('references', position, { context: { includeDeclaration } });
    const symbols = () => request('textDocument/documentSymbol');
    const labels = async position => (await query('completion', position)).map(item => item.label);
    const help = async (label, active, position) => {
        const info = await query('signatureHelp', position);
        assert.equal(info?.signatures[0].label, label);
        assert.equal(info.activeSignature, 0);
        assert.equal(info.activeParameter, active);
        return info.signatures[0].parameters.map(p => p.label);
    };

    try {
        await session.sendRequest('initialize', { capabilities: {
            textDocument: { documentSymbol: { hierarchicalDocumentSymbolSupport: true } }
        } });
        await session.sendNotification('initialized', {});
        const header = 'text main(text source){';
        const helper = 'bytes Encode(text input){var raw=Utf8(input);return raw;}';
        const program = header + '\r\n  var bytes=Encode(source); /* 🪐 */ var alias=bytes;\r\n' +
            '  var result=Hex(alias);return result;}\r\n' + helper;
        const refuseInteger = async () => {
            for (const method of ['run', 'trace', 'flow'])
                await assert.rejects(request('monadsharp/' + method, { id: 'main/result' }),
                    e => e.code === -32803 && /text profile.*Run Text Program/.test(e.message));
        };
        const hover = async position => (await query('hover', position))?.contents.value;
        assert.deepEqual(await edit(program), []);
        await refuseInteger();
        const outline = await symbols();
        assert.deepEqual(outline.map(s => s.name), ['main', 'Encode']);
        assert.deepEqual(outline[0].children.map(s => s.name), ['source', 'bytes', 'alias', 'result']);
        assert.match(await hover(at('text main')), /Unicode/);
        assert.match(await hover(at('main(')), /text main\(text source\)/);
        assert.doesNotMatch(await hover(at('main(')), /Default body|May |serial/);
        assert.match(await hover(at('Hex(')), /text Hex\(bytes value\)/);
        assert.match(await hover(at('alias)')), /bytes alias/);
        assert.equal(await query('definition', at('Hex(')), null);
        assert.deepEqual((await query('definition', at('Encode('))).range.start, at('bytes Encode', 6));
        assert.deepEqual((await query('definition', at('alias)'))).range.start, at('alias='));
        assert.deepEqual((await references(at('Encode('), true)).map(r => r.range.start),
            [at('Encode('), at('bytes Encode', 6)]);
        assert.deepEqual((await references(at('bytes='), false)).map(r => r.range.start), [at('=bytes', 1)]);
        await help('bytes Encode(text input)', 0, at('Encode(source', 7));
        await help('text Hex(bytes value)', 0, at('alias)'));

        const available = header + 'var bytes=Utf8(source);var lines=SplitLines(source);var next=';
        await edit(available);
        const operations = {
            Utf8: ['text', 'bytes'], DecodeUtf8: ['bytes', 'text'], Hex: ['bytes', 'text'],
            Unhex: ['text', 'bytes'], Base64: ['bytes', 'text'], Unbase64: ['text', 'bytes'],
            SplitLines: ['text', 'lines'], TrimLines: ['lines', 'lines'], NonEmpty: ['lines', 'lines'],
            Distinct: ['lines', 'lines'], Sort: ['lines', 'lines'], Reverse: ['lines', 'lines'],
            JoinLines: ['lines', 'text'], Trim: ['text', 'text'],
            Concat: ['text', 'text', 'text'], ConcatBytes: ['bytes', 'bytes', 'bytes'],
            AppendLines: ['lines', 'lines', 'lines']
        };
        const completions = await query('completion');
        const names = completions.map(item => item.label);
        for (const [op, [left, result, right]] of Object.entries(operations)) {
            const operand = left === 'text' ? 'source' : left;
            const label = result + ' ' + op + '(' + (right ? left + ' left, ' + right + ' right' : left + ' value') + ')';
            assert.equal(completions.find(item => item.label === op)?.detail, label);
            const diagnostics = await edit(available + op + '(' + (right ? operand + ', ' : ''));
            assert.ok(diagnostics.some(d => d.code.startsWith('MS2')));
            await help(label, right ? 1 : 0);
            assert.deepEqual(await labels(), [operand]);
        }
        for (const name of ['int', 'add', 'read', 'write', 'check', 'serial', 'main'])
            assert.ok(!names.includes(name), name);
        await edit('text main(');
        assert.deepEqual(await labels(), ['text']);
        await edit(header);
        assert.deepEqual((await labels()).sort(), ['return', 'var']);
        await edit(helper + '\n' + header + 'var encoded=Enc');
        const item = (await query('completion')).find(i => i.label === 'Encode');
        assert.equal(item.detail, 'bytes Encode(text input)');
        assert.deepEqual(item.textEdit.range, { start: at('=Enc', 1), end: at() });
        await edit(helper + '\n' + available + 'Encode(');
        assert.deepEqual(await labels(), ['source']);
        await edit(available + 'Hex(bytes);return ');
        assert.deepEqual((await labels()).sort(), ['next', 'source']);
        await edit(header + 'return source;}\n');
        assert.deepEqual((await labels()).sort(), ['bytes', 'lines', 'text']);
        await edit(available + 'Trim(/* 🪐 ');
        assert.deepEqual(await labels(), []);
        assert.equal(await query('signatureHelp'), null);
        await edit(available + 'read(input.');
        assert.equal(await request('monadsharp/hostArgument', { position: at() }), null);
        assert.deepEqual(await labels(), []);
        assert.equal(await query('signatureHelp'), null);

        const mismatch = header + '/* 🪐 */ var bad=Hex(source);return bad;}';
        const errors = await edit(mismatch);
        assert.deepEqual(errors.map(d => d.code), ['MS5108']);
        assert.equal(errors[0].severity, 1);
        assert.deepEqual(errors[0].range, { start: at('Hex(source', 4), end: at('Hex(source', 10) });
        assert.deepEqual((await query('definition', at('Hex(source', 4))).range.start, at('source'));
        await refuseInteger();
        for (const [source, code] of [
            ['serial ' + header + 'return source;}', 'MS5100'],
            ['text main(){return bad;}', 'MS5102'],
            [header + 'var bytes=Utf8(source);return bytes;}', 'MS5109'],
            [header + 'var bad=read(source);return bad;}', 'MS5106'],
            [header + 'var bad=main(source);return bad;}', 'MS5110'],
            [header + Array.from({length:257}, (_, i) => 'var v' + i + '=Trim(source);').join('') +
                'return source;}', 'MS5111']
        ]) assert.ok((await edit(source)).some(d => d.code === code), code);

        // Changing the same buffer back to a v0 program must restore its binder and commands.
        const nominal = 'type text(int); text main(){var n=7;var wrapped=text(n);return wrapped;}';
        assert.deepEqual(await edit(nominal), []);
        assert.match(await hover(at('text main')), /Nominal text/);
        assert.deepEqual((await query('definition', at('text(n)'))).range.start, at('text(int)'));
        assert.ok(!(await labels(at('text(n)'))).includes('Utf8'));
        assert.equal((await request('monadsharp/run')).reference.values.result, 7);
        assert.ok((await request('monadsharp/flow')).nodes.length);
        assert.ok((await request('monadsharp/trace', { id: 'main/n' })).nodes.length);
        assert.deepEqual(await edit('int main(){var text=read(input.name);return text;}'), []);
        assert.equal(await request('monadsharp/hostArgument', { position: at('input.', 6) }), 'input');
        assert.ok((await labels(at('read('))).includes('add'));
        assert.deepEqual(await edit(program), []);
        await refuseInteger();
        const close = once(updates, 'diagnostics');
        await session.sendNotification('textDocument/didClose', { textDocument: { uri } });
        assert.deepEqual((await close)[0].diagnostics, []);
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}

const timeout = setTimeout(() => { console.error('Text profile protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS text diagnostics, catalog signatures, scoped navigation and profile isolation'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
