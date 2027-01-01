// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { EventEmitter, once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
async function test(hierarchical) {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = new EventEmitter();
    session.onNotification('textDocument/publishDiagnostics', p => updates.emit('diagnostics', p));
    session.listen();
    const uri = 'untitled:typing-λ.msf';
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
        const { capabilities } = await session.sendRequest('initialize', { capabilities: hierarchical ? {
            textDocument: { documentSymbol: { hierarchicalDocumentSymbolSupport: true } }
        } : {} });
        assert.deepEqual(capabilities.completionProvider.triggerCharacters, ['.']);
        assert.deepEqual(capabilities.signatureHelpProvider.triggerCharacters, ['(', ',']);
        assert.equal(capabilities.referencesProvider, true);
        assert.equal(capabilities.documentSymbolProvider, true);
        await session.sendNotification('initialized', {});

        const incomplete = 'int main(){\r\n  var seed=1; /* 🍎 */ var n=add(seed, ';
        const errors = await edit(incomplete);
        assert.ok(errors.length > 0 && errors.every(d => d.severity === 3 && d.code.startsWith('MS2')));
        for (const d of errors) assert.deepEqual(d.range, { start: at(), end: at() });
        const outline = await symbols();
        if (!hierarchical) {
            assert.deepEqual(outline.map(s => s.name), ['main', 'seed', 'n']);
            assert.equal(outline[1].containerName, 'main');
            assert.deepEqual(outline[1].location.range.start, at('seed'));
            assert.equal(outline[1].location.uri, uri);
            return;
        }
        assert.equal(outline[0].name, 'main');
        assert.deepEqual(outline[0].selectionRange.start, at('main'));
        assert.deepEqual(outline[0].children.map(s => s.name), ['seed', 'n']);
        assert.deepEqual(await labels(), ['seed']);
        assert.deepEqual(await help('add(int left, int right)', 1), ['int left', 'int right']);
        await help('add(int left, int right)', 0, at('seed,'));
        assert.equal(await query('signatureHelp', at('main()', 5)), null);
        const use = at('seed,');
        assert.match((await query('hover', use)).contents.value, /^Local seed/);
        assert.deepEqual((await query('definition', use)).range.start, at('seed'));
        assert.deepEqual((await references(use, true)).map(r => r.range.start), [at('seed'), use]);
        assert.deepEqual((await references(at('seed'), false)).map(r => r.range.start), [use]);
        for (const method of ['flow', 'run', 'trace'])
            await assert.rejects(request('monadsharp/' + method, { id: 'main/n' }), e => e.code === -32803);
        assert.deepEqual(await edit(incomplete + 'seed); return n;}'), []);
        assert.equal((await request('monadsharp/run')).reference.values.result, 2);
        assert.equal((await references(use, true)).length, 3);
        assert.equal(await query('signatureHelp', at('); return', 1)), null);

        const helper = 'int Twice(int arg){return arg + arg;}\n';
        const body = helper + 'int main(){var arg=2;var x=';
        await edit(body + 'Tw');
        const match = (await query('completion')).find(item => item.label === 'Twice');
        assert.equal(match.detail, 'int Twice(int arg)');
        assert.deepEqual(match.textEdit, { range: { start: at('=Tw', 1), end: at() }, newText: 'Twice' });
        await edit(body + 'Twice(');
        await help('int Twice(int arg)', 0);
        assert.deepEqual((await query('definition', at('=Twice', 1))).range.start, at('Twice'));
        const hint = (await query('hover', at('Twice'))).contents.value;
        assert.match(hint, /int Twice\(int arg\)/);
        assert.doesNotMatch(hint, /Default body|May |Serial body/);
        assert.equal((await references(at('int arg', 4), true)).length, 3);
        assert.deepEqual(await labels(), ['arg']);
        await edit(body + 'Twice(arg);return unknown;}');
        assert.deepEqual((await query('definition', at('=Twice', 1))).range.start, at('Twice'));
        assert.equal((await references(at('var arg', 4), true)).length, 2);
        await assert.rejects(request('monadsharp/flow'), /MS3020/);

        const pair = 'record Pair { int left; int right; } ';
        const make = pair + 'int main(){var a=1;var p=Pair(a,';
        await edit(make);
        await help('Pair(int left, int right)', 1);
        await edit(make + 'a);return p.');
        assert.deepEqual(await labels(), ['left', 'right']);
        assert.deepEqual((await symbols())[0].children.map(s => s.name), ['left', 'right']);
        await edit(pair + 'int Get(Pair p){return p.r');
        assert.deepEqual(await labels(), ['right']);
        await edit(pair + 'int Get(Pair p){return p.left;} int main(){return 1;}');
        assert.equal((await references(at('p.left', 2), true)).length, 2);
        await edit('fn pair(){let n=1;return{one=n,two=n};} fn main(){let p=call pair();return{x=p.');
        assert.deepEqual(await labels(), ['one', 'two']);
        await edit('fn pair(a,b){return{x=b};} fn main(){let n=1;let p=call pair(n,');
        await help('fn pair(a, b)', 1);
        assert.deepEqual(await labels(), ['n']);

        await edit('');
        assert.ok((await labels()).includes('record'));
        await edit('int main(){');
        assert.ok((await labels()).includes('var'));
        await edit('fn main(){');
        assert.ok((await labels()).includes('let'));
        await edit('int main(){var a=1; var b=write(');
        assert.deepEqual(await labels(), ['output']);
        await edit('int main(){var a=1; var b=write(output.total, ');
        assert.deepEqual(await labels(), ['a']);
        await edit('int main(){var a=1; var b=read(');
        assert.deepEqual(await labels(), ['input']);
        for (const [fragment, expected] of [
            ['read(input.', 'input'], ['read(input.fl', 'input'], ['write(output.', 'output'],
            ['read(output.', null], ['write(output.total, output.', null],
            ['add(input.', null], ['1; // read(input.', null]
        ]) {
            await edit('int main(){var a=' + fragment);
            assert.equal(await request('monadsharp/hostArgument', {position:at()}), expected, fragment);
        }
        for (const suffix of ['// ,)', '/* ,)', '/*/']) {
            await edit(incomplete + suffix);
            assert.deepEqual(await labels(), []);
            assert.equal(await query('signatureHelp'), null);
        }
        await edit(incomplete + '/* ,) */');
        await help('add(int left, int right)', 1);
        await edit('int main(){var a=1;if guard(a){var hidden=2;} var b=add(');
        assert.deepEqual(await labels(), ['a']);
        // A missing delimiter belongs to the unfinished declaration, not the next one.
        const broken = 'int Broken(){var n=1;return n';
        const adjacent = await edit(broken + '\r\n' + helper + 'int main(){var n=1;var result=Twice(n);return result;}');
        assert.ok(adjacent.length && adjacent.every(d => d.range.start.line === 0 && d.range.end.line === 0));
        assert.deepEqual((await symbols()).map(s => s.name), ['Broken', 'Twice', 'main']);
        assert.deepEqual((await query('definition', at('=Twice', 1))).range.start, at('Twice'));
        assert.match((await query('hover', at('=Twice', 1))).contents.value, /Function Twice/);
        assert.equal((await references(at('Twice'), true)).length, 2);
        assert.equal((await references(at('var n', 4), false)).length, 1);
        await edit(helper + helper + 'int main(){var n=1;var result=Twice(');
        assert.equal(await query('signatureHelp'), null);
        assert.equal(await query('definition', at('=Twice', 1)), null);
        await edit('record Pair { int x; int x; } int Get(Pair p){return p.');
        assert.deepEqual(await labels(), []);
        await edit('type Id(int); int Get(Id id){var a=value(id);return a;} int main(){var n=1;var id=Id(');
        await help('Id(int value)', 0);
        assert.deepEqual(await labels(), ['n']);
        await edit('int main(){var n=1;var x=Later(n);return x;} int Later(int arg){return arg;}');
        await help('int Later(int arg)', 0, at('Later(n', 6));
        const replacement = (await query('completion', at('Later(n'))).find(item => item.label === 'Later');
        assert.deepEqual(replacement.textEdit.range, { start: at('Later(n'), end: at('Later(n', 5) });
        await edit('int main(){var a=1;if guard(a){var hidden=2;}');
        assert.ok((await labels()).includes('var'));
        await edit('int main(){var existing=1;var ');
        assert.deepEqual(await labels(), []);
        await edit('int main(){var x=1;var flag=check(x);if (flag) {var side=1; return side;} else {return ');
        const alternate = await labels();
        assert.ok(!alternate.includes('side') && alternate.includes('flag') && alternate.includes('add'));
        await edit('record Pair { int log; } int main(){var n=1;var output=Pair(n);' +
            'var saved=write(output.log, output.log);return saved;}');
        assert.deepEqual(await references(at('output.log', 7), true), []);
        assert.deepEqual((await references(at('int log', 4), false)).map(r => r.range.start), [at(', output.log', 9)]);
        assert.deepEqual(await references(at('output.log'), true), []);
        assert.equal(await query('signatureHelp', at('return saved', 7)), null);

        const localized = await edit(helper + 'int main(){var n=1;return typo;}');
        assert.equal(localized.length, 1);
        assert.equal(localized[0].severity, 1);
        assert.deepEqual(localized[0].range, { start: at('typo'), end: at('typo', 4) });
        assert.equal(await query('definition', at('typo')), null);
        assert.deepEqual(await references(at('typo'), true), []);
        await assert.rejects(query('completion', { line: 99, character: 0 }), e => e.code === -32602);

        const close = once(updates, 'diagnostics');
        await session.sendNotification('textDocument/didClose', { textDocument: { uri } });
        assert.deepEqual((await close)[0].diagnostics, []);
        await assert.rejects(symbols(), /closed/);
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}

const timeout = setTimeout(() => { console.error('IntelliSense protocol timeout'); process.exit(1); }, 30000);
test(false).then(() => test(true))
    .then(() => console.log('PASS completions, signature help, references, symbols, partial navigation and diagnostics'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
