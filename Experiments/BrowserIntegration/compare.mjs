// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {readFileSync, readdirSync} from 'node:fs';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {test} from 'node:test';
import {checkCompiler, invalid} from '../Editor/tests/browser/compilerContract.mjs';
import {checkCompilerNotices} from '../BrowserWasm/notices.mjs';

if (process.argv.length !== 3) throw new Error('Supply the prepared integration directory.');
const asset = (dir, name) => pathToFileURL(resolve(process.argv[2], dir, name));
const single = name => asset('standalone', name);
const pair = name => asset('bundle', name);
const {createStandaloneCompiler} = await import(single('BrowserWasm.Standalone.mjs'));
const {createCompilerBackend} = await import(single('compilerBackend.mjs'));
const {loadProgram} = await import(single('playground.mjs'));
const {createWasmCompiler} = await import(pair('compiler.mjs'));
const {instantiateBrowserWasm} = await import(pair('BrowserWasm.mjs'));
const image = readFileSync(single('give-compiler.wasm'));
const module = new WebAssembly.Module(image);
const translate = createStandaloneCompiler(module);
const reference = createWasmCompiler(instantiateBrowserWasm,
    readFileSync(pair('compiler.wasm')), readFileSync(pair('offset.wasm')));
const backend = createCompilerBackend(translate, loadProgram);
const loop = `int main(int n) {
    var result = 0;
    for (var i = 0; i < n; i++) {
        if (i % 2 == 0) { result += i; } else { result--; }
    }
    return result;
}`;

test('one compiler without imports serves successive edits', async () => {
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    checkCompilerNotices(resolve(process.argv[2], 'standalone'));
    assert.deepEqual(readdirSync(single('.')).sort(), [
        'BrowserWasm.Standalone.mjs', 'LICENSE', 'NOTICE', 'Unicode-LICENSE.txt', 'compilerBackend.mjs', 'compilerDiagnostics.mjs',
        'entry.mjs', 'give-compiler.wasm', 'playground.mjs'
    ]);
    await checkCompiler(backend, './no-prebuilt-program.wasm');
});

test('program bytes survive refusals and match the two-entry compiler', async () => {
    const program = translate(loop);
    assert.equal(program.offset, -1);
    const saved = program.bytes.slice();
    assert.deepEqual(WebAssembly.Module.imports(new WebAssembly.Module(saved)), []);
    const badName = '// 📦\r\n' + invalid;
    for (const [source, offset] of [[badName, badName.indexOf('missing')], ['', 0]]) {
        const failure = translate(source);
        assert.equal(failure.bytes.length, 0);
        assert.equal(failure.offset, offset);
        assert.deepEqual(failure, reference(source));
        await assert.rejects(backend.compile({source}), error => {
            assert.equal(error.name, 'CompilerRefusal');
            assert.equal(error.locationFor(source).offset, offset);
            assert.equal(error.locationFor(source + ' '), null);
            return true;
        });
    }
    assert.deepEqual(translate('int main(int n){return n+1;}'), reference('int main(int n){return n+1;}'));
    assert.deepEqual(program.bytes, saved);
    assert.deepEqual(program, reference(loop));
    const run = await backend.compile({source: loop});
    for (const [input, answer] of [[-1n, '0'], [0n, '0'], [5n, '4'], [8n, '8']])
        assert.deepEqual(run(input), {output: answer, diagnostics: []});
});

test('loop transfers skip faults and preserve earlier executables', async () => {
    const source = `int main(int n) {
        var total = 0;
        for (var i = 0; i < n; i++) {
            if (i == 1) { continue; }
            if (i == 4) { break; }
            total += 6 / (i - 1);
        }
        return total;
    }`;
    const reply = translate(source);
    assert.equal(reply.offset, -1);
    assert.deepEqual(reply, reference(source));
    const run = await backend.compile({source});
    for (const [n, output] of [[0n, '0'], [2n, '-6'], [3n, '0'], [4n, '3'], [9n, '3']])
        assert.deepEqual(run(n), {output, diagnostics: []});
    const faulty = await backend.compile({source: source.replace('continue;', 'total++;')});
    assert.deepEqual(faulty(2n), {output: '', diagnostics: ['DivisionByZero']});
    assert.deepEqual(run(2n), {output: '-6', diagnostics: []});
});

test('early returns preserve scalar indexing and do not demand the other branch', async () => {
    const source = `namespace Catalog;
        record Label { string text; int index; }
        int Read(Label item) {
            if (item.index < 0) { return Length(item.text); }
            return CodePointAt(item.text, item.index);
        }
        public int main(int n) {
            return Read(Label("a🎸b", n));
        }`;
    const reply = translate(source);
    assert.equal(reply.offset, -1);
    assert.deepEqual(reply, reference(source));
    const run = await backend.compile({source});
    assert.deepEqual(run(-1n), {output: '4', diagnostics: []});
    assert.deepEqual(run(0n), {output: '97', diagnostics: []});
    assert.deepEqual(run(1n), {output: '127928', diagnostics: []});
    assert.deepEqual(run(2n), {output: '98', diagnostics: []});
    assert.deepEqual(run(3n), {output: '', diagnostics: ['Bounds']});

    for (const expression of ['missing', 'item.missing']) {
        const typo = source.replace('item.index);', expression + ');');
        const bad = translate(typo);
        assert.deepEqual(bad, reference(typo));
        assert.equal(bad.bytes.length, 0);
        assert.equal(bad.offset, typo.indexOf('missing'));
        await assert.rejects(backend.compile({source: typo}), error => {
            assert.equal(error.name, 'CompilerRefusal');
            assert.equal(error.locationFor(typo).offset, bad.offset);
            assert.equal(error.locationFor(source), null);
            return true;
        });
    }
    const changed = await backend.compile({source: source.replace('🎸', '雪')});
    assert.deepEqual(changed(-1n), {output: '3', diagnostics: []});
    assert.deepEqual(changed(1n), {output: '38634', diagnostics: []});
    assert.deepEqual(run(1n), {output: '127928', diagnostics: []});
});

test('bounded tail calls preserve old arguments, faults and refusal points', async () => {
    const turn = `int Turn(int x, int n, int y) {
        if (n <= 0) { return x; }
        return Turn(y, n - 1, x);
    }
    public int main(int n) { return Turn(7, n, 9); }`;
    const sum = `// 📦\r\nint AddDown(int n, int x) {
        if (n <= 0) { return x; }
        return AddDown(n - 1, x + n);
    }
    public int main(int n) { return AddDown(n, 0); }`;
    for (const source of [turn, sum]) {
        const reply = translate(source);
        assert.equal(reply.offset, -1);
        assert.deepEqual(reply, reference(source));
    }
    const swap = await backend.compile({source: turn});
    assert.deepEqual(swap(100000n), {output: '7', diagnostics: []});
    assert.deepEqual(swap(100001n), {output: '9', diagnostics: []});
    const add = await backend.compile({source: sum});
    assert.deepEqual(add(65535n), {output: '2147450880', diagnostics: []});
    assert.deepEqual(add(65536n), {output: '', diagnostics: ['Overflow']});

    const increasing = sum.replace('n - 1', 'n + 1');
    const nested = sum.replace('return AddDown(n -', 'return 1 + AddDown(n -');
    for (const source of [increasing, nested]) {
        const failure = translate(source);
        assert.deepEqual(failure, reference(source));
        assert.equal(failure.bytes.length, 0);
        assert.equal(failure.offset, source.indexOf('AddDown(n '));
        await assert.rejects(backend.compile({source}), error => {
            assert.equal(error.name, 'CompilerRefusal');
            assert.equal(error.locationFor(source).offset, failure.offset);
            return true;
        });
    }
    assert.deepEqual(add(4n), {output: '10', diagnostics: []});
    assert.deepEqual(swap(5n), {output: '9', diagnostics: []});
});

test('option payloads and fallbacks run only on demand', async () => {
    async function compile(expression) {
        const source = 'public int main(int n){return ' + expression + ';}';
        const reply = translate(source);
        assert.equal(reply.offset, -1, expression);
        assert.deepEqual(reply, reference(source));
        return backend.compile({source});
    }
    const value = await compile('Optional(n != 0, 42 / (n - 1)).value');
    assert.deepEqual(value(0n), {output: '0', diagnostics: []});
    assert.deepEqual(value(1n), {output: '', diagnostics: ['DivisionByZero']});
    assert.deepEqual(value(-2147483648n), {output: '', diagnostics: ['Overflow']});
    assert.deepEqual(value(3n), {output: '21', diagnostics: []});
    const present = await compile('Optional(n >= 0, 1 / 0).hasValue');
    assert.deepEqual(present(-1n), {output: '0', diagnostics: []});
    assert.deepEqual(present(0n), {output: '1', diagnostics: []});

    const required = await compile('Require(n > 0, n)');
    assert.deepEqual(required(0n), {output: '', diagnostics: ['Contract']});
    const attempted = await compile('Attempt(Require(n > 0, n)).error');
    assert.deepEqual(attempted(0n), {output: '4', diagnostics: []});
    const recovered = await compile('Recover(8 / n, 1 / 0)');
    assert.deepEqual(recovered(2n), {output: '4', diagnostics: []});
    assert.deepEqual(recovered(0n), {output: '', diagnostics: ['DivisionByZero']});
    assert.deepEqual(required(7n), {output: '7', diagnostics: []});
});

test('the adapter refuses wrong modules and malformed input', () => {
    assert.throws(() => new WebAssembly.Module(image.subarray(0, 5)), WebAssembly.CompileError);
    assert.throws(() => createStandaloneCompiler(new WebAssembly.Module(readFileSync(pair('compiler.wasm')))),
        /import-free Give compiler/);
    assert.throws(() => translate('\ud800'), /Invalid Unicode/);
});

test('long edits preserve program bytes, refusal offsets and reuse after memory growth', async () => {
    const prefix = ' '.repeat((1 << 20) + 1);
    const identity = 'int main(int n){return n;}';
    const result = translate(prefix + identity);
    assert.ok(result.bytes.length);
    assert.deepEqual(result, reference(identity));
    const bad = prefix + '// 📦\r\n' + invalid;
    assert.deepEqual(translate(bad), {bytes: new Uint8Array(), offset: bad.indexOf('missing')});
    const run = await backend.compile({source: 'int main(int n){return 12/n;}'});
    assert.deepEqual(run(0n), {output: '', diagnostics: ['DivisionByZero']});
    assert.deepEqual(run(3n), {output: '4', diagnostics: []});
});
