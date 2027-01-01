// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {test} from 'node:test';
import {checkCompiler, invalid} from '../Editor/tests/browser/compilerContract.mjs';
import {checkCompilerNotices} from '../BrowserWasm/notices.mjs';

if (process.argv.length !== 3) throw new Error('Supply the prepared bundle directory.');
checkCompilerNotices(process.argv[2]);
const asset = name => pathToFileURL(resolve(process.argv[2], name));
const {instantiateBrowserWasm} = await import(asset('BrowserWasm.mjs'));
const {loadProgram} = await import(asset('playground.mjs'));
const {createBackend} = await import(asset('backend.mjs'));
const {createCompilerBackend} = await import(asset('compilerBackend.mjs'));
const {createWasmCompiler} = await import(asset('compiler.mjs'));
const image = readFileSync(asset('compiler.wasm'));
const offsets = readFileSync(asset('offset.wasm'));
const backend = createBackend(image, offsets);
const url = './never-fetch-an-answer.wasm';
const compile = source => backend.compile({url, source});

test('the same URL accepts edits and retains the old executable', () => checkCompiler(backend, url));

test('source locations use the supplied UTF-16 text and failed edits are recoverable', async () => {
    const source = '// 📦\r\n' + invalid;
    await assert.rejects(compile(source), error => {
        assert.equal(error.name, 'CompilerRefusal');
        assert.deepEqual(error.locationFor(source), {offset: source.indexOf('missing'), line: 2, column: 26});
        assert.equal(error.locationFor(source.slice(1)), null);
        return true;
    });
    await assert.rejects(compile(''), /UTF-16 offset 0\)/);
    await assert.rejects(compile('\ud800'), /well-formed Unicode/);
    const translate = createWasmCompiler(instantiateBrowserWasm, image, offsets);
    assert.throws(() => translate('\ud800'), /Give status 5/);
    await assert.rejects(compile(null), TypeError);
    const repaired = await compile(source.replace('missing', 'n + 2'));
    assert.deepEqual(repaired(12n), {output: '14', diagnostics: []});
});

test('the unary adapter keeps checked arithmetic and rejects truncating conversions', async () => {
    const divide = await compile('int main(int n) { return n / (n - 2); }');
    assert.deepEqual(divide(2n), {output: '', diagnostics: ['DivisionByZero']});
    assert.deepEqual(divide(4n), {output: '2', diagnostics: []});
    for (const input of [-2147483649n, 2147483648n, 1, '3'])
        assert.throws(() => divide(input), RangeError);
    await assert.rejects(compile('int main() { return 7; }'), /one integer input/);
    await assert.rejects(compile('int main(int a, int b) { return a + b; }'), /one integer input/);
    const call = await compile('int main(int n) { return square(n)+1; } int square(int x) { return x*x; }');
    assert.deepEqual(call(14n), {output: '197', diagnostics: []});
    assert.deepEqual(call(50000n), {output: '', diagnostics: ['Overflow']});
    assert.deepEqual(divide(4n), {output: '2', diagnostics: []});
});

test('updates preserve earlier record snapshots across helper calls', async () => {
    const price = await compile(`namespace Sales;
        record Quote { int amount; int fee; }
        Quote Apply(Quote q) { return Quote(q.amount + q.fee, q.fee); }
        public int main(int n) {
            var original = Quote(n, 3);
            var revised = original;
            revised = Apply(revised);
            return revised.amount - original.amount;
        }`);
    assert.deepEqual(price(14n), {output: '3', diagnostics: []});
    assert.deepEqual(price(2147483647n), {output: '', diagnostics: ['Overflow']});
    assert.deepEqual(price(-2147483648n), {output: '3', diagnostics: []});
});

test('reject swapped entries, damaged programs and invalid diagnostic offsets', async () => {
    assert.throws(() => createBackend(offsets, image), /Unexpected browser compiler signature/);
    assert.throws(() => createBackend(image, image), /Unexpected browser compiler signature/);
    assert.throws(() => createBackend(image.subarray(0, 5), offsets), WebAssembly.CompileError);
    const broken = createCompilerBackend(() => ({bytes: Uint8Array.of(0, 97, 115), offset: -1}), loadProgram);
    await assert.rejects(broken.compile({source: invalid}), /Invalid WebAssembly module/);
    for (const response of [{status: 5}, {status: 0, value: -1}, {status: 0, value: invalid.length + 1}]) {
        let first = true;
        const translate = createWasmCompiler(() => {
            if (!first) return () => response;
            first = false;
            return () => ({status: 0, value: new Uint8Array()});
        }, image, offsets);
        assert.throws(() => translate(invalid), response.status ? /Give status 5/ : /diagnostic offset/);
    }
});
